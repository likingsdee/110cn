"""Read-only HTTPS/auth regression; negative POSTs intentionally omit X-GM-Token.

Never prints credentials, the GM token, characters, or response bodies.
"""
import argparse
import base64
import hashlib
import http.client
import json
from pathlib import Path
import ssl
from urllib.parse import urlparse


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--credentials', required=True)
    parser.add_argument('--certificate', required=True)
    parser.add_argument('--connect-ip', help='Optional loopback connection with the public Host and verified IP SAN')
    args = parser.parse_args()
    credentials = json.loads(Path(args.credentials).read_text(encoding='utf-8'))
    public_url = urlparse(credentials['url'])
    assert public_url.scheme == 'https', 'HTTPS credentials URL required'
    public_ip = public_url.hostname
    public_port = public_url.port or 443
    public_host = public_ip if public_port == 443 else public_ip + ':' + str(public_port)
    public_origin = 'https://' + public_host
    destination = args.connect_ip or public_ip
    context = ssl.create_default_context(cafile=args.certificate)
    # Connecting to loopback still pins the certificate and checks its public IP SAN below.
    context.check_hostname = not args.connect_ip
    authorization = 'Basic ' + base64.b64encode(
        (credentials['username'] + ':' + credentials['password']).encode('ascii')).decode('ascii')
    results = []
    tls_protocols = set()

    def request(name, path, expected, auth=authorization, origin=None, host=public_host, body=None):
        connection = http.client.HTTPSConnection(destination, public_port, context=context, timeout=12)
        try:
            connection.connect()
            tls_protocols.add(connection.sock.version())
            certificate = connection.sock.getpeercert()
            assert ('IP Address', public_ip) in certificate.get('subjectAltName', ()), 'IP SAN mismatch'
            fingerprint = hashlib.sha256(connection.sock.getpeercert(binary_form=True)).hexdigest().upper()
            assert fingerprint == credentials['certificateSha256'], 'Certificate fingerprint mismatch'
            headers = {'Host': host, 'Connection': 'close'}
            if auth is not None:
                headers['Authorization'] = auth
            if origin is not None:
                headers['Origin'] = origin
            if body is not None:
                headers['Content-Type'] = 'application/json'
            connection.request('GET' if body is None else 'POST', path, body=body, headers=headers)
            response = connection.getresponse()
            data = response.read(2 * 1024 * 1024)
            assert response.status == expected, name + ': unexpected HTTP ' + str(response.status)
            assert response.getheader('Cache-Control') == 'no-store', name + ': missing no-store'
            if expected == 401:
                assert response.getheader('WWW-Authenticate', '').startswith('Basic '), name + ': missing challenge'
                assert b'"token"' not in data and b'"characters"' not in data, name + ': anonymous API data'
            results.append(dict(name=name, status=response.status, passed=True))
            return data
        finally:
            connection.close()

    request('anonymous page challenged', '/', 401, auth=None)
    anonymous = request('anonymous status challenged', '/api/s9a1/status', 401, auth=None)
    request('anonymous characters challenged', '/api/s9a1/characters', 401, auth=None)
    request('anonymous script challenged', '/s9a1.js', 401, auth=None)
    wrong = 'Basic ' + base64.b64encode(b'gmadmin:deliberately-incorrect').decode('ascii')
    request('wrong password challenged', '/', 401, auth=wrong)
    request('authenticated page', '/', 200)
    status = json.loads(request('authenticated status', '/api/s9a1/status', 200))
    assert status.get('ready') is True and status.get('loaded', 0) > 0, 'GM catalog not ready'
    assert status.get('token') and status['token'].encode('ascii') not in anonymous, 'Token isolation failed'
    request('authenticated characters', '/api/s9a1/characters', 200)
    request('authenticated item search', '/api/s9a1/items?q=1107', 200)
    request('public same origin accepted', '/api/s9a1/status', 200, origin=public_origin)
    if public_port == 443:
        request('explicit HTTPS port accepted', '/', 200, host=public_ip + ':443')
    else:
        request('Host with missing HTTPS port rejected', '/', 403, host=public_ip)
    request('foreign Host rejected', '/', 403, host='example.invalid')
    request('lookalike Host rejected', '/', 403, host=public_ip + '.example.invalid')
    request('foreign Origin rejected', '/', 403, origin='https://example.invalid')
    request('null Origin rejected', '/', 403, origin='null')
    request('HTTP Origin rejected', '/', 403, origin='http://' + public_ip)
    request('loopback Origin rejected', '/', 403, origin='http://127.0.0.1:17871')
    request('same origin POST without GM token rejected', '/api/s9a1/grant', 403,
            origin=public_origin, body=b'{}')
    request('overlong request rejected', '/api/s9a1/grant', 413,
            origin=public_origin, body=b' ' * 8193)
    print(json.dumps(dict(passed=len(results), destination=destination, port=public_port, catalogReady=True,
                         catalogLoaded=status['loaded'], certificateSha256=credentials['certificateSha256'],
                         mutationsSent=False, negotiatedTls=sorted(tls_protocols), results=results), indent=2))


if __name__ == '__main__':
    main()
