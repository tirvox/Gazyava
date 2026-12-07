"""Runs the actual API against an isolated SQLite-backed Turso protocol fixture."""
import base64
import json
import os
from pathlib import Path
import socket
import sqlite3
import struct
import zlib
import subprocess
import threading
import time
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

db = sqlite3.connect(':memory:', check_same_thread=False)
db.execute("CREATE TABLE gazyava_users (username TEXT PRIMARY KEY COLLATE NOCASE, password_hash TEXT NOT NULL, avatar_file TEXT, created_at TEXT NOT NULL)")
db.execute("INSERT INTO gazyava_users(username,password_hash,created_at) VALUES ('LegacyUser','fixture','2026-01-01')")
db.commit()
gate = threading.Lock()

class TursoFixture(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        payload = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        results = []
        with gate:
            for request in payload['requests']:
                stmt = request['stmt']
                try:
                    cursor = db.execute(stmt['sql'], [a.get('value') for a in stmt.get('args', [])])
                    rows = [[{'type': 'null'} if value is None else {'type': 'text', 'value': str(value)} for value in row] for row in cursor.fetchall()]
                    db.commit()
                    results.append({'type': 'ok', 'response': {'result': {'rows': rows}}})
                except sqlite3.Error as error:
                    results.append({'type': 'error', 'error': {'message': str(error)}})
        body = json.dumps({'results': results}).encode()
        self.send_response(200)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(body)))
        self.end_headers()
        self.wfile.write(body)

fixture = ThreadingHTTPServer(('127.0.0.1', 0), TursoFixture)
threading.Thread(target=fixture.serve_forever, daemon=True).start()
with socket.socket() as available:
    available.bind(('127.0.0.1', 0))
    port = available.getsockname()[1]
root = Path(__file__).resolve().parents[1]
env = os.environ.copy()
env.update(TURSO_DATABASE_URL=f'http://127.0.0.1:{fixture.server_port}', TURSO_AUTH_TOKEN='fixture', ASPNETCORE_URLS=f'http://127.0.0.1:{port}', MARKET_ADMIN_KEY='fixture-admin')
proc = subprocess.Popen(['dotnet', str(root / 'bin/Debug/net10.0/Gazyava.Api.dll')], cwd=root, env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

def api(route, body=None, token=None, expected=200, method=None, admin=False):
    headers = {'Content-Type': 'application/json'}
    if token:
        headers['Authorization'] = 'Bearer ' + token
    if admin:
        headers['X-Market-Admin-Key'] = 'fixture-admin'
    request = urllib.request.Request(f'http://127.0.0.1:{port}' + route, headers=headers, data=None if body is None else json.dumps(body).encode(), method=method)
    try:
        with urllib.request.urlopen(request, timeout=15) as response:
            status, content = response.status, response.read()
    except urllib.error.HTTPError as error:
        status, content = error.code, error.read()
    assert status == expected, (route, status, content)
    return json.loads(content) if content else None

try:
    for _ in range(100):
        try:
            api('/health')
            break
        except (OSError, urllib.error.URLError):
            time.sleep(.1)
    a = api('/api/auth/register', {'username': 'TestAlpha', 'password': 'fixture-password'})['token']
    b = api('/api/auth/register', {'username': 'TestBravo', 'password': 'fixture-password'})['token']
    admin_token = api('/api/auth/register', {'username': 'admin', 'password': 'fixture-password'})['token']
    assert api('/api/market/sections') == {'configs': True, 'scripts': True, 'cosmetics': True}
    api('/api/market/sections/configs', {'enabled': False}, method='PUT', expected=403)
    api('/api/market/admin/verify', {}, a, method='POST', admin=True, expected=403)
    api('/api/market/admin/verify', {}, admin_token, method='POST', expected=401)
    api('/api/market/admin/verify', {}, admin_token, method='POST', admin=True)
    api('/api/market/sections/configs', {'enabled': False}, a, method='PUT', admin=True, expected=403)
    api('/api/market/sections/configs', {'enabled': False}, admin_token, method='PUT', admin=True)
    assert api('/api/market/sections')['configs'] is False
    api('/api/market/configs', expected=403)
    api('/api/market/sections/configs', {'enabled': True}, admin_token, method='PUT', admin=True)
    item = api('/api/market', {'kind': 'configs', 'title': 'Example', 'body': '{}'}, a)['id']
    assert api('/api/market/item/' + item + '/votes')['likes'] == 0
    api('/api/market/item/' + item + '/vote', {'value': 1}, expected=401, method='PUT')
    api('/api/market/item/' + item + '/vote', {'value': 1}, a, method='PUT')
    api('/api/market/item/' + item + '/vote', {'value': -1}, b, method='PUT')
    assert api('/api/market/item/' + item + '/votes', token=a) == {'likes': 1, 'dislikes': 1, 'vote': 1}
    api('/api/market/item/' + item + '/vote', {'value': 0}, a, method='PUT')
    assert api('/api/market/item/' + item + '/votes')['likes'] == 0
    api('/api/friends', expected=401)
    api('/api/friends', {'nick': 'TestAlpha', 'action': 'send'}, a, 400)
    api('/api/friends', {'nick': 'TestBravo', 'action': 'send'}, a)
    assert len(api('/api/friends', token=b)['incoming']) == 1
    api('/api/friends', {'nick': 'TestAlpha', 'action': 'cancel'}, b)
    assert len(api('/api/friends', token=b)['incoming']) == 1, 'recipient cannot cancel sender request'
    api('/api/friends', {'nick': 'TestBravo', 'action': 'cancel'}, a)
    assert not api('/api/friends', token=b)['incoming']
    api('/api/friends', {'nick': 'TestBravo', 'action': 'send'}, a)
    api('/api/friends', {'nick': 'TestAlpha', 'action': 'decline'}, b)
    assert not api('/api/friends', token=a)['outgoing']
    api('/api/friends', {'nick': 'TestBravo', 'action': 'send'}, a)
    api('/api/friends', {'nick': 'TestAlpha', 'action': 'accept'}, b)
    assert api('/api/friends', token=a)['friends'][0]['nick'] == 'TestBravo'
    assert api('/api/friends', token=b)['friends'][0]['nick'] == 'TestAlpha'
    api('/api/friends', {'nick': 'TestBravo', 'action': 'remove'}, a)
    assert not api('/api/friends', token=b)['friends']
    api('/api/players/publish', {'gameName': 'GameAlpha', 'cosmetics': ['hat_test']}, a)
    result = api('/api/players/query', {'names': ['GameAlpha']})
    assert result[0]['username'] == 'TestAlpha' and result[0]['cosmetics'] == ['hat_test']
    api('/api/skin', {'png': 'invalid'}, a, 400)
    def chunk(kind, data):
        return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data) & 0xffffffff)
    png = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', 64, 64, 8, 6, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(bytes(64 * (1 + 64 * 4)))) + chunk(b'IEND', b'')
    encoded = base64.b64encode(png).decode()
    api('/api/skin', {'png': encoded}, a)
    assert api('/api/skin', token=a)['png'] == encoded
    assert not api('/api/skin', token=b)['png'], 'skins belong to accounts, not launcher installation'
    api('/api/skin/TestAlpha', token=b, expected=403)
    api('/api/friends', {'nick': 'TestBravo', 'action': 'send'}, a)
    api('/api/friends', {'nick': 'TestAlpha', 'action': 'accept'}, b)
    assert api('/api/skin/TestAlpha', token=b)['skin'] == encoded
    assert not api('/api/skin/TestBravo', token=a)['skin']
    api('/api/skin', expected=401)
    assert api('/api/players/query', {'names': ['GameAlpha']})[0]['skin'] == encoded
    api('/api/players/publish', {'gameName': 'GameAlpha', 'cosmetics': []}, a)
    cleared = api('/api/players/query', {'names': ['GameAlpha']})[0]
    assert cleared['skin'] == encoded and cleared['cosmetics'] == [], 'cosmetic updates preserve uploaded skin'
    api('/api/skin', {'png': ''}, a)
    assert not api('/api/skin', token=a)['png']
    assert not api('/api/players/query', {'names': ['GameAlpha']})[0]['skin']
    api('/api/players/query', {'names': ['bad/name']}, expected=400)
    assert api('/api/auth/session', token=a)['username'] == 'TestAlpha'
    legacy = api('/api/profile/LegacyUser')
    alpha = api('/api/auth/session', token=a)
    bravo = api('/api/auth/session', token=b)
    assert legacy['id'] > 0 and len({legacy['id'], alpha['id'], bravo['id']}) == 3
    run = 'a' * 32
    api('/api/playtime', {'runId': run, 'seconds': 60}, a)
    api('/api/playtime', {'runId': run, 'seconds': 60}, a)
    api('/api/playtime', {'runId': run, 'seconds': 30}, a)
    assert api('/api/profile/TestAlpha')['playMinutes'] == 1, 'launcher and game cannot double-count a run'
    api('/api/playtime', {'runId': run, 'seconds': 600}, b)
    assert api('/api/profile/TestBravo')['playMinutes'] == 0, 'another account cannot claim the run'
    api('/api/playtime', {'runId': 'b' * 32, 'seconds': 60}, a)
    assert api('/api/profile/TestAlpha')['playMinutes'] == 2
    api('/api/profile', {'bio': '', 'showServer': True, 'showPlaytime': False}, a)
    assert api('/api/profile/TestAlpha')['playMinutes'] is None
    restored = api('/api/auth/login', {'username': 'TestAlpha', 'password': 'fixture-password'})
    assert restored['id'] == alpha['id'] and restored['playMinutes'] == 2
    assert api('/api/profile/LegacyUser')['id'] == legacy['id']
    print('PASS: migrated/stable IDs, cumulative playtime, duplicate/out-of-order reports, account isolation, privacy, login persistence')
    print('PASS: requests, cancel ownership, decline, mutual accept, removal, appearance exchange, input validation, session restore')
    print('PASS: Market section controls, vote ownership, counts, and replacement')
finally:
    proc.terminate()
    proc.wait(timeout=10)
    fixture.shutdown()
    db.close()
