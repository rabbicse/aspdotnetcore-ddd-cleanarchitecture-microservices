import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:wallet_mobile/core/http/api_client.dart';
import 'package:wallet_mobile/core/http/api_exception.dart';
import 'package:wallet_mobile/core/storage/key_value_store.dart';
import 'package:wallet_mobile/features/auth/data/auth_repository.dart';
import 'package:wallet_mobile/features/auth/data/chabi_auth_api.dart';

http.Response _tokens(String access, String refresh, {int expiresIn = 900}) => http.Response(
  jsonEncode({
    'data': {
      'access_token': access,
      'token_type': 'Bearer',
      'expires_in': expiresIn,
      'refresh_token': refresh,
      'refresh_expires_in': 2592000,
      'session_id': 's1',
    },
    'meta': {'request_id': 'r1'},
  }),
  200,
);

void main() {
  late InMemoryKeyValueStore store;
  late DateTime now;
  late List<http.Request> requests;

  AuthRepository repository(Future<http.Response> Function(http.Request) handler) {
    requests = [];
    final client = MockClient((request) {
      requests.add(request);
      return handler(request);
    });
    return AuthRepository(
      api: ChabiAuthApi(
        ApiClient(httpClient: client, baseUrl: Uri.parse('http://chabi.test')),
        clientId: 'app_1',
      ),
      store: store,
      clock: () => now,
    );
  }

  setUp(() {
    store = InMemoryKeyValueStore();
    now = DateTime.utc(2026, 12, 16, 9);
  });

  test('signs in with the public client id and keeps the tokens in the store', () async {
    final repo = repository((_) async => _tokens('a1', 'r1'));

    await repo.signIn('ada@example.com', 'dev-password-1');

    expect(requests.single.url.path, '/api/v1/auth/login');
    expect(jsonDecode(requests.single.body), {
      'client_id': 'app_1',
      'email': 'ada@example.com',
      'password': 'dev-password-1',
    });
    expect(await repo.accessToken(), 'a1');
    expect(await repository((_) async => http.Response('', 500)).restore(), isNotNull);
  });

  test('registers, then signs in (register returns no tokens)', () async {
    final repo = repository(
      (request) async =>
          request.url.path.endsWith('/register') ? http.Response('{"data":{"id":"u1"}}', 201) : _tokens('a1', 'r1'),
    );

    await repo.register('ada@example.com', 'dev-password-1', name: 'Ada');

    expect(requests.map((r) => r.url.path), ['/api/v1/auth/register', '/api/v1/auth/login']);
    expect(jsonDecode(requests.first.body)['name'], 'Ada');
  });

  test('refreshes an expiring token once, even for concurrent requests', () async {
    final repo = repository(
      (request) async => request.url.path.endsWith('/refresh') ? _tokens('a2', 'r2') : _tokens('a1', 'r1'),
    );
    await repo.signIn('ada@example.com', 'dev-password-1');
    now = now.add(const Duration(minutes: 15));

    final tokens = await Future.wait([repo.accessToken(), repo.accessToken()]);

    expect(tokens, ['a2', 'a2']);
    final refreshes = requests.where((r) => r.url.path.endsWith('/refresh')).toList();
    expect(refreshes, hasLength(1));
    expect(refreshes.single.url.path, '/api/v1/auth/refresh');
    expect(refreshes.single.headers['content-type'], startsWith('application/json'));
    expect(jsonDecode(refreshes.single.body), {'client_id': 'app_1', 'refresh_token': 'r1'});
  });

  test('a refused refresh signs the user out and forgets their data', () async {
    final repo = repository(
      (request) async => request.url.path.endsWith('/refresh')
          ? http.Response('{"error":{"code":"refresh_token_reused","message":"reused"}}', 401)
          : _tokens('a1', 'r1'),
    );
    await repo.signIn('ada@example.com', 'dev-password-1');
    await store.write(StoreKeys.customerId, 'c1');
    var signedOut = false;
    repo.signedOut.listen((_) => signedOut = true);

    expect(await repo.refresh(), isFalse);
    await Future<void>.delayed(Duration.zero);

    expect(signedOut, isTrue);
    expect(repo.session, isNull);
    expect(store.values, isEmpty);
  });

  test('keeps the rotated refresh token for the next refresh', () async {
    var issued = 1;
    final repo = repository((request) async {
      if (!request.url.path.endsWith('/refresh')) return _tokens('a1', 'r1');
      issued++;
      return _tokens('a$issued', 'r$issued');
    });
    await repo.signIn('ada@example.com', 'dev-password-1');

    expect(await repo.refresh(), isTrue);
    expect(await repo.refresh(), isTrue);

    final sent = requests
        .where((r) => r.url.path == '/api/v1/auth/refresh')
        .map((r) => jsonDecode(r.body)['refresh_token']);
    expect(sent, ['r1', 'r2']);
    expect(repo.session!.refreshToken, 'r3');
    expect(jsonDecode((await store.read(StoreKeys.session))!)['refreshToken'], 'r3');
  });

  test('a failing Chabi (5xx, 429) keeps the session', () async {
    for (final status in [503, 429]) {
      final repo = repository(
        (request) async => request.url.path.endsWith('/refresh')
            ? http.Response('{"error":{"code":"unavailable","message":"down"}}', status)
            : _tokens('a1', 'r1'),
      );
      await repo.signIn('ada@example.com', 'dev-password-1');
      var signedOut = false;
      repo.signedOut.listen((_) => signedOut = true);

      await expectLater(repo.refresh(), throwsA(isA<ApiException>()));
      await Future<void>.delayed(Duration.zero);

      expect(signedOut, isFalse);
      expect(repo.session?.refreshToken, 'r1');
      expect(await store.read(StoreKeys.session), isNotNull);
    }
  });

  test('sign-out revokes the refresh token and clears the store', () async {
    final repo = repository(
      (request) async => request.url.path.endsWith('/logout') ? http.Response('', 204) : _tokens('a1', 'r1'),
    );
    await repo.signIn('ada@example.com', 'dev-password-1');

    await repo.signOut();

    expect(requests.last.url.path, '/api/v1/auth/logout');
    expect(jsonDecode(requests.last.body)['refresh_token'], 'r1');
    expect(store.values, isEmpty);
    expect(await repo.accessToken(), isNull);
  });
}
