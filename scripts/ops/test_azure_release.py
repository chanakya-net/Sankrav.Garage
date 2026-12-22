import contextlib
import io
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest import mock

import azure_release

AZURE = Path(__file__).resolve().parents[2] / 'infra/azure'
NEW = {name: f'ghcr.io/chanakya-net/sankrav.garage/{name}@sha256:{digit * 64}'
       for name, digit in (('api', 'a'), ('web', 'b'), ('migrate', 'c'))}


class FakeAzure:
    """Answers the az commands that the tool uses and records every change."""

    def __init__(self):
        self.database = 'Ready'
        self.migration = ['Running', 'Succeeded']
        self.unhealthy = set()
        self.locked = set()
        self.names = [*azure_release.APPS.values(), azure_release.MIGRATE_JOB]
        self.images = {}
        self.stale_answers = 0
        self.changes = []

    def run(self, command, **_):
        words = [word for word in command[1:] if not word.startswith('-')]
        options = dict(zip(command, command[1:]))
        answer = self.answer(' '.join(words), options.get('-n'), options.get('--image'))
        if isinstance(answer, Exception):
            return subprocess.CompletedProcess(command, 1, '', str(answer))
        return subprocess.CompletedProcess(command, 0, json.dumps(answer), '')

    def answer(self, words, name, image):
        if words.startswith('postgres'):
            return self.database
        if words.startswith('resource list'):
            return self.names
        if words.startswith('containerapp job execution show'):
            return self.migration.pop(0) if len(self.migration) > 1 else self.migration[0]
        if words.startswith('containerapp job start'):
            self.changes.append(('start', name))
            return 'run-1'
        if ' update ' in words:
            if (name, image) in self.locked:
                return RuntimeError('(Conflict) busy')
            self.images[name] = image
            self.changes.append(('image', name))
            return name
        if 'PUBLIC_ORIGIN' in words:
            return 'https://garage.example.test'
        latest = 'new' if name in self.images else 'old'
        if latest == 'new' and self.stale_answers > 0:
            self.stale_answers -= 1
            latest = 'old'
        ready = 'old' if name in self.unhealthy else latest
        return {'image': self.images.get(name, 'previous'), 'latest': latest, 'ready': ready}


class AzureReleaseTests(unittest.TestCase):
    def setUp(self):
        self.azure = FakeAzure()
        self.pages = []
        self.site_answers = True

    def run_tool(self, command, images=None):
        clock = iter(range(0, 10**9, 30))
        output = io.StringIO()
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'images.json'
            path.write_text(json.dumps({'initial_images': images or NEW}))
            with (
                mock.patch('subprocess.run', self.azure.run),
                mock.patch('time.sleep'),
                mock.patch('time.monotonic', lambda: next(clock)),
                mock.patch('azure_release.answers', lambda url: self.pages.append(url) or self.site_answers),
                contextlib.redirect_stdout(output),
            ):
                return azure_release.main([command, str(path)]), output.getvalue()

    def test_migration_runs_the_new_image_and_leaves_the_apps_alone(self):
        code, _ = self.run_tool('migrate')
        self.assertEqual(0, code)
        self.assertEqual([('image', 'caj-garage-migrate-dev'), ('start', 'caj-garage-migrate-dev')], self.azure.changes)
        self.assertEqual(NEW['migrate'], self.azure.images['caj-garage-migrate-dev'])

    def test_failed_or_endless_migration_stops_the_release(self):
        for ending in ('Failed', 'Running'):
            self.azure.migration = [ending]
            code, output = self.run_tool('migrate')
            self.assertEqual(1, code)
            self.assertIn('The apps were not changed', output)

    def test_the_api_moves_before_the_web_app_and_both_are_checked(self):
        code, _ = self.run_tool('apps')
        self.assertEqual(0, code)
        self.assertEqual(
            [('image', 'caj-garage-migrate-dev'), ('image', 'ca-garage-api-dev'), ('image', 'ca-garage-web-dev')], self.azure.changes)
        self.assertEqual({
            'caj-garage-migrate-dev': NEW['migrate'], 'ca-garage-api-dev': NEW['api'], 'ca-garage-web-dev': NEW['web']}, self.azure.images)
        self.assertEqual([f'https://garage.example.test{page}' for page in azure_release.PAGES], self.pages)

    def test_unhealthy_api_is_put_back_and_the_web_app_is_left_alone(self):
        self.azure.unhealthy = {'ca-garage-api-dev'}
        code, output = self.run_tool('apps')
        self.assertEqual(1, code)
        self.assertIn('The new api did not become healthy. The previous images were put back', output)
        self.assertEqual('previous', self.azure.images['ca-garage-api-dev'])
        self.assertNotIn('ca-garage-web-dev', self.azure.images)

    def test_both_apps_are_put_back_when_the_site_does_not_answer(self):
        self.site_answers = False
        code, output = self.run_tool('apps')
        self.assertEqual(1, code)
        self.assertIn('/ does not answer', output)
        self.assertEqual(['previous', 'previous'], [self.azure.images[app] for app in azure_release.APPS.values()])

    def test_one_failed_restore_does_not_stop_the_other(self):
        self.site_answers = False
        self.azure.locked = {('ca-garage-web-dev', 'previous')}
        code, output = self.run_tool('apps')
        self.assertEqual(1, code)
        self.assertIn('so did putting back: web', output)
        self.assertEqual('previous', self.azure.images['ca-garage-api-dev'])

    def test_old_revision_is_not_mistaken_for_the_new_one(self):
        self.azure.stale_answers = 3
        self.assertEqual(0, self.run_tool('apps')[0])
        self.azure.images.clear()
        self.azure.stale_answers = 10**6
        self.assertEqual(1, self.run_tool('apps')[0])

    def test_release_needs_a_running_database_and_a_finished_first_deployment(self):
        self.azure.database = 'Stopped'
        self.assertIn('PostgreSQL is "Stopped"', self.run_tool('migrate')[1])
        self.azure.database = 'Ready'
        self.azure.names.remove('ca-garage-web-dev')
        code, output = self.run_tool('check')
        self.assertEqual(1, code)
        self.assertIn('Not in Azure yet: ca-garage-web-dev', output)
        self.assertEqual([], self.azure.changes)

    def test_only_our_images_pinned_by_digest_are_accepted(self):
        for wrong in ('ghcr.io/someone/sankrav.garage/api@sha256:' + 'a' * 64, NEW['web'], NEW['api'][:-1], NEW['api'] + '\n'):
            code, output = self.run_tool('apps', {**NEW, 'api': wrong})
            self.assertEqual(1, code)
            self.assertIn('api image', output)
        self.assertEqual({}, self.azure.images)

    def test_azure_messages_are_reduced_to_their_code(self):
        self.azure.answer = lambda *_: RuntimeError('(AuthorizationFailed) person@example.com lacks access to /subscriptions/123')
        code, output = self.run_tool('check')
        self.assertEqual(1, code)
        self.assertIn('AuthorizationFailed', output)
        self.assertNotIn('person@example.com', output)
        self.assertNotIn('123', output)

    def test_names_match_the_azure_definitions(self):
        settings = (AZURE / 'envs/dev/settings.tf').read_text()
        for name in (*azure_release.APPS.values(), azure_release.MIGRATE_JOB):
            self.assertIn(f'"{name}"', settings)
        self.assertIn(f'"{azure_release.SERVER}.postgres.database.azure.com"', settings)
        self.assertIn(f'"{azure_release.GROUP}"', (AZURE / 'envs/dev/main.tf').read_text())
        self.assertIn(f'"{azure_release.GROUP}"', (AZURE / 'bootstrap/main.tf').read_text())
        self.assertIn(f'"{azure_release.SERVER_GROUP}"', (AZURE / 'common/main.tf').read_text())
        self.assertIn(f'"{azure_release.SERVER}"', (AZURE / 'common/database.tf').read_text())
        self.assertIn(
            f'resourceGroups/{azure_release.SERVER_GROUP}', (AZURE / 'bootstrap/role-assignments.tf').read_text())


if __name__ == '__main__':
    unittest.main()