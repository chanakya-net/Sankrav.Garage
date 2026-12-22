"""Move the Garage Dev apps in Azure to a set of tested images. Used by .github/workflows/deploy.yml.

  azure_release.py check images.json     confirm the images and that Azure is ready for a release
  azure_release.py migrate images.json   run the database migration job with the new image
  azure_release.py apps images.json      switch the API, then the web app, and check them; put the old images back if one fails

Workflow logs are public, so Azure's own messages are reduced to their error code.
"""
import argparse
import json
from pathlib import Path
import re
import subprocess
import sys
import time
import urllib.error
import urllib.request

GROUP = 'Sankrav-dev-Garage'
SERVER_GROUP = 'Sankrav-dev-Common'
SERVER = 'psql-sankrav-common-dev'
APPS = {'api': 'ca-garage-api-dev', 'web': 'ca-garage-web-dev'}
MIGRATE_JOB = 'caj-garage-migrate-dev'
IMAGE = r'ghcr\.io/chanakya-net/sankrav\.garage/{}@sha256:[0-9a-f]{{64}}'
# The web app answers the first page itself and passes the second to the API. The database is covered earlier: Azure reports the
# API as ready only after it has reached its database.
PAGES = ('/', '/health')
POLL_SECONDS = 10
JOB_MINUTES = 35
APP_MINUTES = 10


class ReleaseError(Exception):
    """A problem to show as one plain sentence."""


def az(*arguments):
    result = subprocess.run(
        ['az', *arguments, '--only-show-errors', '--output', 'json'], capture_output=True, text=True, check=False)
    if result.returncode != 0:
        code = re.search(r'\((\w+)\)', result.stderr)
        command = ' '.join(part for part in arguments[:3] if not part.startswith('-'))
        raise ReleaseError(f'"az {command}" failed ({code[1] if code else "no error code"}).')
    return json.loads(result.stdout or 'null')


def read_images(path):
    images = json.loads(path.read_text())['initial_images']
    if set(images) != {*APPS, 'migrate'}:
        raise ReleaseError('Expected exactly the api, web and migrate images.')
    for name, image in images.items():
        if not re.fullmatch(IMAGE.format(name), image):
            raise ReleaseError(f'The {name} image is not one of ours pinned by digest.')
    return images


def check(_):
    state = az('postgres', 'flexible-server', 'show', '-g', SERVER_GROUP, '-n', SERVER, '--query', 'state')
    if state != 'Ready':
        raise ReleaseError(f'PostgreSQL is "{state}". Start it, then run this again.')
    existing = az('resource', 'list', '-g', GROUP, '--query', "[?starts_with(type, 'Microsoft.App/')].name")
    missing = {*APPS.values(), MIGRATE_JOB} - set(existing)
    if missing:
        raise ReleaseError(f'Not in Azure yet: {", ".join(sorted(missing))}. Finish the first deployment in infra/azure/README.md.')
    print('Images are pinned, PostgreSQL is running, and the apps and the job exist.')


def migrate(images):
    check(images)
    set_job_image(images)
    execution = az('containerapp', 'job', 'start', '-g', GROUP, '-n', MIGRATE_JOB, '--query', 'name')
    print(f'Started migration {execution}.', flush=True)

    def finished():
        status = az(
            'containerapp', 'job', 'execution', 'show', '-g', GROUP, '-n', MIGRATE_JOB,
            '--job-execution-name', execution, '--query', 'properties.status')
        if status in ('Failed', 'Stopped', 'Degraded'):
            raise ReleaseError(f'The migration ended as "{status}". The apps were not changed.')
        return status == 'Succeeded'

    wait_for(finished, JOB_MINUTES, 'The migration did not finish in time. The apps were not changed.')
    print('The migration succeeded.')


def set_job_image(images):
    az('containerapp', 'job', 'update', '-g', GROUP, '-n', MIGRATE_JOB, '--image', images['migrate'], '--query', 'name')


def apps(images):
    # An infrastructure change may have put the previous image back on the migration job.
    set_job_image(images)
    previous = {}
    try:
        for name, app in APPS.items():
            before = revision(app)
            previous[name] = before['image']
            switch(app, images[name])
            wait_for(
                lambda app=app, image=images[name], before=before: runs(app, image, before), APP_MINUTES,
                f'The new {name} did not become healthy.')
            print(f'{name} is healthy on the new image.', flush=True)
        check_pages()
    except ReleaseError as problem:
        put_back(previous)
        raise ReleaseError(f'{problem} The previous images were put back. The database keeps its new version.') from None


def switch(app, image):
    az('containerapp', 'update', '-g', GROUP, '-n', app, '--image', image, '--query', 'name')


def put_back(previous):
    """Undo in reverse order. One failure must not stop the other app from being restored."""
    failed = []
    for name in reversed(previous):
        try:
            switch(APPS[name], previous[name])
        except ReleaseError:
            failed.append(name)
    if failed:
        raise ReleaseError(f'The release failed, and so did putting back: {", ".join(failed)}. Check the apps in Azure now.')


def revision(app):
    return az(
        'containerapp', 'show', '-g', GROUP, '-n', app, '--query',
        'properties.{image:template.containers[0].image,latest:latestRevisionName,ready:latestReadyRevisionName}')


def runs(app, image, before):
    now = revision(app)
    # Right after an update Azure can still name the old revision, which is healthy but is not the new image.
    replaced = before['image'] == image or now['latest'] != before['latest']
    return replaced and now['image'] == image and now['latest'] == now['ready']


def check_pages():
    # The web app answers only on its own address, which may be a custom domain.
    origin = az(
        'containerapp', 'show', '-g', GROUP, '-n', APPS['web'], '--query',
        "properties.template.containers[0].env[?name=='PUBLIC_ORIGIN'].value | [0]")
    for page in PAGES:
        wait_for(lambda page=page: answers(f'{origin}{page}'), 2, f'{page} does not answer.')
    print('Garage opens, and the API answers through it.')


def answers(url):
    try:
        with urllib.request.urlopen(url, timeout=15) as response:
            return response.status == 200
    except (urllib.error.URLError, TimeoutError):
        return False


def wait_for(condition, minutes, problem):
    deadline = time.monotonic() + minutes * 60
    while not condition():
        if time.monotonic() >= deadline:
            raise ReleaseError(problem)
        time.sleep(POLL_SECONDS)


def main(arguments=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('command', choices=('check', 'migrate', 'apps'))
    parser.add_argument('images', type=Path)
    options = parser.parse_args(arguments)
    try:
        images = read_images(options.images)
        {'check': check, 'migrate': migrate, 'apps': apps}[options.command](images)
    except ReleaseError as problem:
        print(f'::error::{problem}')
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())