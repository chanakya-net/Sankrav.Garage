import base64
import contextlib
from http.server import BaseHTTPRequestHandler, HTTPServer
import io
import json
from pathlib import Path
import re
import threading
import unittest
from unittest import mock

import vault_setup

AZURE = Path(__file__).resolve().parents[2] / 'infra/azure'
KEYS = [base64.b64encode(bytes([number]) * 32).decode() for number in range(3)]
CREDENTIALS = ['garage-dev-v1', 'p@ss/w+rd=', *KEYS]
ANSWERS = ['smtp.example.com', 'mailer-login', 'p@ss word=1', 'no-reply@example.com']


class FakeVault(HTTPServer):
    """Speaks the part of the Key Vault API that the tool uses."""

    def __init__(self):
        super().__init__(('127.0.0.1', 0), FakeVaultRequests)
        self.stored = {}
        self.refuse = None


class FakeVaultRequests(BaseHTTPRequestHandler):
    def do_GET(self):
        kind, name, _ = self.path.split('?')[0].strip('/').split('/')
        self.reply({'value': [{'id': name}] if (kind, name) in self.server.stored else []})

    def do_PUT(self):
        self.store()

    def store(self):
        kind, name, *_ = self.path.split('?')[0].strip('/').split('/')
        body = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        if self.server.refuse is None:
            self.server.stored[kind, name] = body
        self.reply({})

    def reply(self, body):
        assert self.headers['Authorization'] == 'Bearer test-token'
        data = json.dumps(body).encode()
        self.send_response(self.server.refuse or 200)
        self.send_header('Content-Length', str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *_):
        pass


class VaultSetupTests(unittest.TestCase):
    def setUp(self):
        self.server = FakeVault()
        thread = threading.Thread(target=self.server.serve_forever)
        thread.start()
        self.addCleanup(self.server.server_close)
        self.addCleanup(thread.join)
        self.addCleanup(self.server.shutdown)

    def run_tool(self, command, answers=(), terminal=True):
        output = io.StringIO()
        replies = iter(answers)
        url = f'http://127.0.0.1:{self.server.server_port}'
        with (
            mock.patch('builtins.input', lambda _: next(replies)),
            mock.patch('getpass.getpass', lambda _: next(replies)),
            mock.patch('sys.stdin') as stdin,
            contextlib.redirect_stdout(output),
            contextlib.redirect_stderr(output),
        ):
            stdin.isatty.return_value = terminal
            code = vault_setup.main([command] if command else [], lambda _: vault_setup.Vault(url, lambda: 'test-token'))
        self.assertIsNone(next(replies, None), 'every answer should have been asked for')
        return code, output.getvalue()

    def secret(self, name):
        return self.server.stored['secrets', name]['value']

    def test_generated_secrets_have_the_format_the_api_expects_and_stay_private(self):
        code, output = self.run_tool('generate')
        self.assertEqual(0, code)
        values = [self.secret(name) for name in vault_setup.RANDOM_SECRETS]
        self.assertEqual(len(values), len(set(values)))
        for value in values:
            self.assertEqual(32, len(base64.b64decode(value, validate=True)))
            self.assertNotIn(value, output)

    def test_generating_again_replaces_nothing(self):
        self.run_tool('generate')
        before = dict(self.server.stored)
        _, output = self.run_tool('generate')
        self.assertEqual(before, self.server.stored)
        self.assertEqual(3, output.count('already there'))

    def test_entered_values_are_saved_and_never_repeated(self):
        code, output = self.run_tool('enter', ANSWERS)
        self.assertEqual(0, code)
        self.assertEqual(ANSWERS, [self.secret(item.name) for item in vault_setup.ITEMS])
        for item in vault_setup.ITEMS:
            self.assertIn(item.title, output)
        for value in ANSWERS[1:3]:
            self.assertNotIn(value, output)

    def test_running_without_a_command_asks_for_the_values(self):
        code, _ = self.run_tool(None, ANSWERS)
        self.assertEqual(0, code)
        self.assertEqual(ANSWERS[2], self.secret('dotplus-smtp-password'))

    def test_wrong_values_are_asked_for_again(self):
        answers = ['https://smtp.example.com:587', ANSWERS[0], *ANSWERS[1:3], 'not-an-address', ANSWERS[3]]
        code, output = self.run_tool('enter', answers)
        self.assertEqual(0, code)
        self.assertIn('not a server name', output)
        self.assertEqual('smtp.example.com', self.secret('dotplus-smtp-host'))
        self.assertEqual('no-reply@example.com', self.secret('dotplus-smtp-from-email'))

    def test_items_can_be_skipped_and_added_later(self):
        _, output = self.run_tool('enter', [*ANSWERS[:3], ''])
        self.assertNotIn(('secrets', 'dotplus-smtp-from-email'), self.server.stored)
        self.assertIn('Still to add: SENDER EMAIL ADDRESS', output)
        self.run_tool('enter', ['', 'n', '', ANSWERS[3]])
        self.assertEqual(ANSWERS[3], self.secret('dotplus-smtp-from-email'))
        self.assertEqual(ANSWERS[2], self.secret('dotplus-smtp-password'))

    def test_saved_value_is_replaced_only_after_confirmation(self):
        self.run_tool('enter', ANSWERS)
        self.run_tool('enter', ['', '', 'y', 'new-password', ''])
        self.assertEqual('new-password', self.secret('dotplus-smtp-password'))
        self.assertEqual(ANSWERS[1], self.secret('dotplus-smtp-username'))

    def test_missing_permission_is_explained(self):
        self.server.refuse = 403
        code, output = self.run_tool('generate')
        self.assertEqual(1, code)
        self.assertIn('needs the temporary role', output)

    def test_missing_permission_stops_before_the_first_question(self):
        self.server.refuse = 403
        for command in ('enter', 'messages'):
            code, output = self.run_tool(command)
            self.assertEqual(1, code)
            self.assertIn('needs the temporary role', output)
            self.assertNotIn('You need', output)

    def test_values_cannot_be_piped_in(self):
        for command in ('enter', 'messages'):
            with self.assertRaises(SystemExit):
                self.run_tool(command, terminal=False)
        self.assertEqual({}, self.server.stored)

    def test_messages_credentials_are_saved_and_never_repeated(self):
        code, output = self.run_tool('messages', CREDENTIALS)
        self.assertEqual(0, code)
        self.assertEqual(
            'amqps://garage-dev-v1:p%40ss%2Fw%2Brd%3D@rabbitmq-dev.sankrav.com:5671/dev', self.secret('garage-messaging-amqp-uri'))
        self.assertEqual(KEYS, [self.secret(item.name) for item in vault_setup.MESSAGES_ITEMS])
        for value in CREDENTIALS[1:]:
            self.assertNotIn(value, output)
        self.assertNotIn('p%40ss', output)

    def test_messages_credentials_that_are_cut_off_or_pasted_twice_are_asked_for_again(self):
        answers = ['garage dev', *CREDENTIALS[:2], KEYS[0][:-5], KEYS[0], KEYS[0], *KEYS[1:]]
        code, output = self.run_tool('messages', answers)
        self.assertEqual(0, code)
        self.assertIn('That is not complete', output)
        self.assertIn('already pasted that', output)
        self.assertEqual(KEYS[1], self.secret('garage-messaging-status-token'))

    def test_a_broker_password_is_never_saved_without_its_username(self):
        _, output = self.run_tool('messages', ['garage-dev-v1', '', *KEYS])
        self.assertNotIn(('secrets', 'garage-messaging-amqp-uri'), self.server.stored)
        self.assertIn('Still to add: BROKER PASSWORD', output)
        self.run_tool('messages', [*CREDENTIALS[:2], '', '', 'y', KEYS[2]])
        self.assertIn('garage-dev-v1', self.secret('garage-messaging-amqp-uri'))
        self.assertEqual(KEYS[0], self.secret('garage-messaging-encryption-key'))

    def test_status_counts_every_item(self):
        self.run_tool('generate')
        _, output = self.run_tool('status')
        self.assertIn('3 of 7 items', output)

    def test_items_match_the_names_the_api_may_read(self):
        vault = (AZURE / 'bootstrap/vault.tf').read_text().split('api_secrets = [')[1].split(']')[0]
        settings = (AZURE.parents[1] / 'deploy/k3s/api.yaml').read_text()
        items = {*vault_setup.RANDOM_SECRETS, *(item.name for item in vault_setup.ITEMS), vault_setup.LATER,
                 *vault_setup.MESSAGES_SECRETS}
        self.assertEqual(items, set(re.findall(r'^\s+"([^"]+)"', vault, re.M)))
        self.assertEqual(items, set(re.findall(r'\bkey: ([a-z-]+)', settings)))


if __name__ == '__main__':
    unittest.main()