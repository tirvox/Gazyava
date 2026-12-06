"""Runs the actual API against an isolated SQLite-backed Turso protocol fixture."""
import base64
import json
import os
from pathlib import Path
import socket
import sqlite3
import subprocess
import threading
import time
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

db = sqlite3.connect(':memory:', check_same_thread=False)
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
env.update(TURSO_DATABASE_URL=f'http://127.0.0.1:{fixture.server_port}', TURSO_AUTH_TOKEN='fixture', ASPNETCORE_URLS=f'http://127.0.0.1:{port}')
proc = subprocess.Popen(['dotnet', str(root / 'bin/Debug/net10.0/Gazyava.Api.dll')], cwd=root, env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

def api(route, body=None, token=None, expected=200):
    headers = {'Content-Type': 'application/json'}
    if token:
        headers['Authorization'] = 'Bearer ' + token
    request = urllib.request.Request(f'http://127.0.0.1:{port}' + route, headers=headers, data=None if body is None else json.dumps(body).encode())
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
    api('/api/skin', {'png': ''}, a)
    api('/api/players/query', {'names': ['bad/name']}, expected=400)
    assert api('/api/auth/session', token=a)['username'] == 'TestAlpha'
    print('PASS: requests, cancel ownership, decline, mutual accept, removal, appearance exchange, input validation, session restore')
finally:
    proc.terminate()
    proc.wait(timeout=10)
    fixture.shutdown()
    db.close()
