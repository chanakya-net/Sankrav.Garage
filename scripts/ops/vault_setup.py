"""Fill the Garage Key Vault without displaying, logging or writing any value to disk.

  python3 scripts/ops/vault_setup.py            paste the email login (same as "enter")
  python3 scripts/ops/vault_setup.py status     show which items exist
  python3 scripts/ops/vault_setup.py generate   create the random secrets
  python3 scripts/ops/vault_setup.py messages   paste the credentials from Sankrav Messages (WhatsApp)

Uses the account signed in to the Azure CLI, which needs the "Key Vault Secrets Officer" role on the vault.
Nothing that already exists is replaced unless you confirm it.
"""
import argparse
import base64
from dataclasses import dataclass
import getpass
import json
import re
import secrets
import subprocess
import sys
import time
from typing import Callable
import urllib.error
import urllib.parse
import urllib.request
import warnings

API_VERSION = '7.4'
RANDOM_SECRETS = ('jwt-signing-key', 'documents-access-code-hmac-key', 'rate-limiting-bucket-key')
# Belongs to connecting sign-in. See infra/azure/README.md.
LATER = 'garage-publisher-certificate'


class SetupError(Exception):
    """A problem to show as one plain sentence."""


def check_host(value):
    if not re.fullmatch(r'(?=.{4,253}$)([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,63}', value):
        raise ValueError('That is not a server name. Leave out https:// and the port number.')
    return value.lower()


def check_sender(value):
    if not re.fullmatch(r'[^@\s<>]+@[^@\s<>]+\.[^@\s<>]+', value):
        raise ValueError('That is not a plain email address.')
    return value


def check_key(value):
    # Messages makes its encryption key and both tokens from 32 random bytes in base64.
    try:
        valid = len(base64.b64decode(value, validate=True)) == 32
    except ValueError:
        valid = False
    if not valid:
        raise ValueError('That is not complete. It must have 44 characters and end with "=". Copy the whole value again.')
    return value


def check_broker_user(value):
    if not re.fullmatch(r'[A-Za-z0-9._-]+', value):
        raise ValueError('That is not a broker username. It has only letters, digits, dots and dashes.')
    return value


@dataclass(frozen=True)
class Item:
    name: str
    title: str
    what: str
    where: str
    example: str
    hidden: bool
    check: Callable[[str], str] = lambda value: value


ITEMS = (
    Item(
        'dotplus-smtp-host', 'SMTP SERVER NAME',
        'The mail server that sends Garage\'s emails to customers.',
        'Your email provider\'s SMTP settings page, called "SMTP server", "Host" or "Outgoing server".',
        'smtp.example.com   (only the name: no https:// and no port number)', False, check_host),
    Item(
        'dotplus-smtp-username', 'SMTP USERNAME',
        'The login name for that mail server.',
        'The same page, called "Username", "Login" or "User ID".',
        'mailer@example.com, or an ID made of letters and digits', True),
    Item(
        'dotplus-smtp-password', 'SMTP PASSWORD',
        'The password that belongs to that username. Many providers call it an SMTP key or app password.',
        'The same page. If it is no longer shown, create a new one there. Your normal mailbox password often does not work.',
        'a long mix of letters, digits and symbols', True),
    Item(
        'dotplus-smtp-from-email', 'SENDER EMAIL ADDRESS',
        'The address customers see in the From line.',
        'Your choice, but the provider must list it, or its domain, as a verified sender.',
        'no-reply@example.com   (only the address, without a name)', False, check_sender),
)


# Garage reaches RabbitMQ under this name, see "hostAliases" in deploy/k3s/api.yaml. "dev" is its virtual host.
BROKER = 'rabbitmq-dev.sankrav.com:5671/dev'
MESSAGES_PAGE = 'The window "Save credentials for sankrav-garage" in Messages, or where you saved its values.'
BROKER_LOGIN = (
    Item(
        'garage-messaging-amqp-uri', 'BROKER USERNAME',
        'The name Garage uses to sign in to the message broker.',
        MESSAGES_PAGE, 'a name made of letters, digits and dashes', False, check_broker_user),
    Item(
        'garage-messaging-amqp-uri', 'BROKER PASSWORD',
        'The password that belongs to that username.',
        MESSAGES_PAGE, 'a long mix of letters, digits and symbols', True),
)
MESSAGES_ITEMS = (
    Item(
        'garage-messaging-encryption-key', 'ENCRYPTION KEY',
        'Locks every message, so that only Messages can read it.',
        MESSAGES_PAGE, '44 characters that end with "="', True, check_key),
    Item(
        'garage-messaging-status-token', 'TEMPLATE AND STATUS TOKEN (also called "manifest token")',
        'Lets Garage read its templates and see what became of a message.',
        MESSAGES_PAGE, '44 characters that end with "="', True, check_key),
    Item(
        'garage-messaging-contact-token', 'CONTACT AND FILE TOKEN (also called "control token")',
        'Lets Garage tell Messages that a customer agreed to WhatsApp messages.',
        MESSAGES_PAGE, '44 characters that end with "="', True, check_key),
)
MESSAGES_SECRETS = (BROKER_LOGIN[0].name, *(item.name for item in MESSAGES_ITEMS))


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *_):
        return None


class Vault:
    def __init__(self, url, token):
        self._url = url
        self._token = token
        self._opener = urllib.request.build_opener(NoRedirect)

    def exists(self, name):
        try:
            return bool(self._call('GET', f'secrets/{name}/versions')['value'])
        except FileNotFoundError:
            return False

    def set_secret(self, name, value):
        self._call('PUT', f'secrets/{name}', {'value': value})

    def _call(self, method, path, body=None):
        request = urllib.request.Request(
            f'{self._url}/{path}?api-version={API_VERSION}',
            data=None if body is None else json.dumps(body).encode(),
            headers={'Authorization': 'Bearer ' + self._token(), 'Content-Type': 'application/json'},
            method=method)
        try:
            with self._opener.open(request, timeout=30) as response:
                return json.load(response)
        except urllib.error.HTTPError as error:
            with error:
                raise explain(error.code, path) from None
        except (urllib.error.URLError, TimeoutError):
            raise SetupError('Cannot reach the vault. Check the network connection and try again.') from None


def explain(status, path):
    if status == 404:
        return FileNotFoundError(path)
    if status in (401, 403):
        return SetupError(
            'Your account may not open this vault yet, so nothing was saved. It needs the temporary role "Key Vault Secrets Officer" '
            'on the vault. After the role is added, wait about 5 minutes and run this again.')
    if status == 409:
        return SetupError(f'{path.split("/")[1]} was deleted earlier and its name is still reserved. Recover it instead of recreating it.')
    return SetupError(f'The vault answered with error {status}. Nothing was saved for this item.')


def azure_token():
    """Return a function that keeps a short-lived Azure token in memory."""
    cached = {'value': '', 'until': 0.0}

    def token():
        if time.monotonic() >= cached['until']:
            result = subprocess.run(
                ['az', 'account', 'get-access-token', '--resource', 'https://vault.azure.net', '--query', 'accessToken', '-o', 'tsv'],
                capture_output=True, text=True, check=False)
            if result.returncode != 0 or not result.stdout.strip():
                raise SetupError('Sign in to Azure first with: az login')
            cached.update(value=result.stdout.strip(), until=time.monotonic() + 240)
        return cached['value']

    return token


def status(vault):
    missing = 0
    names = (*RANDOM_SECRETS, *(item.name for item in ITEMS))
    for name in names:
        found = vault.exists(name)
        missing += not found
        print(f'  {"saved  " if found else "MISSING"}  {name}')
    print(f'\n{len(names) - missing} of {len(names)} items are in the vault.')
    print(f'{LATER}: {"saved" if vault.exists(LATER) else "not there yet, needed only to connect sign-in"}')
    print('\nSankrav Messages (WhatsApp):')
    for name in MESSAGES_SECRETS:
        print(f'  {"saved  " if vault.exists(name) else "MISSING"}  {name}')


def generate(vault):
    for name in RANDOM_SECRETS:
        if vault.exists(name):
            print(f'  kept     {name} (already there)')
            continue
        vault.set_secret(name, base64.b64encode(secrets.token_bytes(32)).decode())
        print(f'  created  {name}')


def check_access(vault):
    """Stop before the first question, so that nobody pastes values that cannot be saved."""
    print('Checking that you may open the vault ...', flush=True)
    vault.exists(RANDOM_SECRETS[0])
    print('Yes, you may.\n')


def enter(vault):
    check_access(vault)
    print('You need four values from your email provider. Have its SMTP settings page open:\n')
    for number, item in enumerate(ITEMS, 1):
        print(f'  {number}. {item.title}')
    print('\nPaste one value at a time, then press Enter. Garage always uses port 587, so you are not asked for a port.')
    print('To skip a value and add it later, press Enter without pasting anything.')
    skipped = []
    for number, item in enumerate(ITEMS, 1):
        print(f'\n[{number} of {len(ITEMS)}] {item.title}')
        print(f'  What it is:  {item.what}\n  Find it at:  {item.where}\n  Looks like:  {item.example}')
        if vault.exists(item.name) and input('  Already saved. Replace it? Type y for yes: ').strip().lower() != 'y':
            print('  Kept the saved value.')
            continue
        value = ask(item)
        if value is None:
            skipped.append(item.title)
            print('  Skipped. Nothing was saved for this item.')
            continue
        vault.set_secret(item.name, value)
        print(f'  Saved in Key Vault as {item.name}.')
    print('\nFinished.' if not skipped else f'\nFinished. Still to add: {", ".join(skipped)}. Run this command again when you have them.')


def messages(vault):
    check_access(vault)
    print('You need five values from Sankrav Messages for the application "sankrav-garage", environment "dev":\n')
    titles = (*(item.title for item in BROKER_LOGIN), *(item.title for item in MESSAGES_ITEMS))
    for number, title in enumerate(titles, 1):
        print(f'  {number}. {title}')
    print('\nThe application, environment and version are not secret, and you are not asked for them. Make sure that they say')
    print('"sankrav-garage" and "dev", and that all five values belong to the same version.')
    print('Paste one value at a time, then press Enter. To skip a value and add it later, press Enter without pasting anything.')
    skipped = []
    used = set()

    def paste(item, number):
        print(f'\n[{number} of {len(titles)}] {item.title}')
        print(f'  What it is:  {item.what}\n  Find it at:  {item.where}\n  Looks like:  {item.example}')
        while (value := ask(item)) in used:
            print('  You already pasted that for another item. Copy the right one and try again.')
        if value is None:
            skipped.append(item.title)
            print('  Skipped. Nothing was saved for this item.')
        else:
            used.add(value)
        return value

    def keep(name, what):
        if not vault.exists(name) or input(f'\n{what} already saved. Replace? Type y for yes: ').strip().lower() == 'y':
            return False
        print('  Kept what is saved.')
        return True

    login = BROKER_LOGIN[0].name
    if not keep(login, 'The broker username and password are'):
        user = paste(BROKER_LOGIN[0], 1)
        password = user and paste(BROKER_LOGIN[1], 2)
        if user and password:
            vault.set_secret(login, f'amqps://{urllib.parse.quote(user, safe="")}:{urllib.parse.quote(password, safe="")}@{BROKER}')
            print(f'  Saved both together in Key Vault as {login}.')
        else:
            print('  Username and password are saved only together, so neither was saved.')
    for number, item in enumerate(MESSAGES_ITEMS, len(BROKER_LOGIN) + 1):
        if keep(item.name, f'{item.title}:'):
            continue
        value = paste(item, number)
        if value is not None:
            vault.set_secret(item.name, value)
            print(f'  Saved in Key Vault as {item.name}.')
    if skipped:
        print(f'\nFinished. Still to add: {", ".join(skipped)}. Run this command again when you have them.')
    else:
        print('\nFinished. Now follow "Connect Messages" in deploy/k3s/README.md: Garage does not use the values before that.')


def ask(item):
    """Return the checked value, or None when the person skips the item."""
    while True:
        if item.hidden:
            raw = getpass.getpass(f'  Paste the {item.title} here (nothing appears while you paste, that is normal): ')
        else:
            raw = input(f'  Paste the {item.title} here: ')
        value = raw.strip()
        if not value:
            return None
        if not value.isprintable():
            print('  That contains hidden control characters. Copy it again and paste it once more.')
            continue
        try:
            checked = item.check(value)
        except ValueError as problem:
            print(f'  {problem} Please try again.')
            continue
        if item.hidden:
            print(f'  Received {len(value)} characters.')
        return checked


def main(arguments=None, connect=lambda name: Vault(f'https://{name}.vault.azure.net', azure_token())):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('command', nargs='?', default='enter', choices=('enter', 'status', 'generate', 'messages'))
    parser.add_argument('--vault', default='kv-sankrav-garage-dev', help='vault name (default: %(default)s)')
    options = parser.parse_args(arguments)
    if not re.fullmatch(r'[a-z][a-z0-9-]{1,22}[a-z0-9]', options.vault):
        parser.error('invalid vault name')
    if options.command in ('enter', 'messages') and not sys.stdin.isatty():
        parser.error(f'run "{options.command}" yourself in a terminal window, so that hidden values stay hidden')
    # Stop instead of showing a password when the terminal cannot hide it.
    warnings.simplefilter('error', getpass.GetPassWarning)
    print(f'Key Vault: {options.vault}\n')
    try:
        {'status': status, 'generate': generate, 'enter': enter, 'messages': messages}[options.command](connect(options.vault))
    except SetupError as problem:
        print(f'\nStopped: {problem}', file=sys.stderr)
        return 1
    except getpass.GetPassWarning:
        print('\nStopped: this terminal cannot hide what you paste. Use the Terminal app.', file=sys.stderr)
        return 1
    except (KeyboardInterrupt, EOFError):
        print('\nStopped. Items already saved are kept.', file=sys.stderr)
        return 130
    return 0


if __name__ == '__main__':
    sys.exit(main())