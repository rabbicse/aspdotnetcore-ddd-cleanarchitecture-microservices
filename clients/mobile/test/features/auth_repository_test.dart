import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:wallet_mobile/core/http/api_client.dart';
import 'package:wallet_mobile/core/http/api_exception.dart';
import 'package:wallet_mobile/core/storage/key_value_store.dart';
import 'package:wallet_mobile/features/auth/data/auth_repository.dart';
import 'package:wallet_mobile/features/auth/data/chabi_auth_api.dart';
import 'package:wallet_mobile/features/auth/domain/mfa.dart';

/// [device]: Chabi's `device` of an application that tracks devices (`{"id", "token"}`, the token only for a new one).
http.Response _tokens(String access, String refresh, {int expiresIn = 900, Map<String, String>? device}) =>
    http.Response(
      jsonEncode({
        'data': {
          'access_token': access,
          'token_type': 'Bearer',
          'expires_in': expiresIn,
          'refresh_token': refresh,
          'refresh_expires_in': 2592000,
          'session_id': 's1',
          'device': ?device,
        },
        'meta': {'request_id': 'r1'},
      }),
      200,
    );

/// Chabi's `401 mfa_required` (service/mfa.go: `details` holds `mfa_token` and `expires_in` as strings).
http.Response _mfaRequired() => http.Response(
  jsonEncode({
    'error': {
      'code': 'mfa_required',
      'message': 'a second step is required; send the mfa_token with a code',
      'details': {'mfa_token': 'mfa-secret-token', 'expires_in': '300'},
    },
    'meta': {'request_id': 'r1'},
  }),
  401,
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

  group('MFA at sign-in', () {
    test('the right password of an MFA account throws a challenge and opens no session', () async {
      final repo = repository((_) async => _mfaRequired());

      final error = await repo
          .signIn('ada@example.com', 'dev-password-1')
          .then<Object?>((_) => null, onError: (Object e) => e);

      expect(error, isA<MfaChallenge>());
      final challenge = error! as MfaChallenge;
      expect(challenge.mfaToken, 'mfa-secret-token');
      expect(challenge.email, 'ada@example.com');
      expect(challenge.expiresAt, now.add(const Duration(minutes: 5)));
      expect(challenge.toString(), isNot(contains('mfa-secret-token')));
      expect(repo.session, isNull);
      expect(store.values, isEmpty);
    });

    test('a code finishes the sign-in through /auth/login/mfa', () async {
      final repo = repository(
        (request) async => request.url.path == '/api/v1/auth/login/mfa' ? _tokens('a1', 'r1') : _mfaRequired(),
      );
      MfaChallenge? challenge;
      try {
        await repo.signIn('ada@example.com', 'dev-password-1');
      } on MfaChallenge catch (c) {
        challenge = c;
      }

      final session = await repo.completeMfa(challenge!, ' 123456 ');

      expect(jsonDecode(requests.last.body), {
        'client_id': 'app_1',
        'mfa_token': 'mfa-secret-token',
        'mfa_code': '123456',
      });
      expect(session.email, 'ada@example.com');
      expect(await repo.accessToken(), 'a1');
      expect(await store.read(StoreKeys.session), isNotNull);
    });

    test('a recovery code is sent as it is typed (Chabi ignores case, spaces and dashes)', () async {
      final repo = repository((_) async => _tokens('a1', 'r1'));
      final challenge = MfaChallenge(
        mfaToken: 't',
        email: 'ada@example.com',
        expiresAt: now.add(const Duration(minutes: 5)),
      );

      await repo.completeMfa(challenge, 'abcd-efgh-ijkl-mnop');

      expect(jsonDecode(requests.single.body)['mfa_code'], 'abcd-efgh-ijkl-mnop');
    });

    test('a wrong code keeps the challenge usable; the error is not refreshed or retried', () async {
      final repo = repository(
        (_) async => http.Response('{"error":{"code":"invalid_mfa_code","message":"the code is incorrect"}}', 401),
      );
      final challenge = MfaChallenge(
        mfaToken: 't',
        email: 'ada@example.com',
        expiresAt: now.add(const Duration(minutes: 5)),
      );

      await expectLater(
        repo.completeMfa(challenge, '000000'),
        throwsA(isA<ApiException>().having((e) => e.code, 'code', 'invalid_mfa_code')),
      );
      expect(requests, hasLength(1));
      expect(repo.session, isNull);
    });

    test('an expired challenge is not sent', () async {
      final repo = repository((_) async => _tokens('a1', 'r1'));
      final challenge = MfaChallenge(mfaToken: 't', email: 'ada@example.com', expiresAt: now);

      await expectLater(
        repo.completeMfa(challenge, '123456'),
        throwsA(isA<ApiException>().having((e) => e.code, 'code', 'invalid_mfa_token')),
      );
      expect(requests, isEmpty);
    });

    test('the mfa_token never shows up in an error message', () {
      final error = ApiException.fromResponse(401, _mfaRequired().body);
      expect(error.details['mfa_token'], 'mfa-secret-token');
      expect(error.fieldErrors, isEmpty);
      expect(error.message, isNot(contains('mfa-secret-token')));
    });
  });

  group('known devices', () {
    Map<String, dynamic> sent(String path) =>
        jsonDecode(requests.lastWhere((r) => r.url.path == path).body) as Map<String, dynamic>;

    test('keeps the device token of the first sign-in and sends it the next time', () async {
      var signIns = 0;
      final repo = repository((request) async {
        if (request.url.path.endsWith('/logout')) return http.Response('', 204);
        signIns++;
        return signIns == 1
            ? _tokens('a1', 'r1', device: {'id': 'd1', 'token': 'chd_first'})
            : _tokens('a2', 'r2', device: {'id': 'd1'});
      });

      await repo.signIn('ada@example.com', 'dev-password-1');
      expect(sent('/api/v1/auth/login'), isNot(contains('device_token')));
      expect(await store.read(StoreKeys.deviceToken), 'chd_first');

      await repo.signOut();
      expect(await store.read(StoreKeys.deviceToken), 'chd_first', reason: 'it names the device, not the session');
      expect(await store.read(StoreKeys.session), isNull);

      await repo.signIn('ada@example.com', 'dev-password-1');
      expect(sent('/api/v1/auth/login')['device_token'], 'chd_first');
      expect(await store.read(StoreKeys.deviceToken), 'chd_first', reason: 'a known device gets no token');
    });

    test('a new token from Chabi (the old one unknown or removed) replaces the stored one', () async {
      await store.write(StoreKeys.deviceToken, 'chd_removed');
      final repo = repository((_) async => _tokens('a1', 'r1', device: {'id': 'd2', 'token': 'chd_second'}));

      await repo.signIn('ada@example.com', 'dev-password-1');

      expect(sent('/api/v1/auth/login')['device_token'], 'chd_removed');
      expect(await store.read(StoreKeys.deviceToken), 'chd_second');
    });

    test('register, then sign in, keeps the token of the new device', () async {
      final repo = repository(
        (request) async => request.url.path.endsWith('/register')
            ? http.Response('{"data":{"id":"u1"}}', 201)
            : _tokens('a1', 'r1', device: {'id': 'd1', 'token': 'chd_new'}),
      );

      await repo.register('ada@example.com', 'dev-password-1');

      expect(await store.read(StoreKeys.deviceToken), 'chd_new');
    });

    test('the MFA step sends the device token and remember_device, and keeps a new token', () async {
      await store.write(StoreKeys.deviceToken, 'chd_known');
      final repo = repository(
        (request) async => request.url.path == '/api/v1/auth/login/mfa'
            ? _tokens('a1', 'r1', device: {'id': 'd3', 'token': 'chd_after_mfa'})
            : _mfaRequired(),
      );
      MfaChallenge? challenge;
      try {
        await repo.signIn('ada@example.com', 'dev-password-1');
      } on MfaChallenge catch (c) {
        challenge = c;
      }
      expect(sent('/api/v1/auth/login')['device_token'], 'chd_known');

      await repo.completeMfa(challenge!, '123456', rememberDevice: true);

      expect(sent('/api/v1/auth/login/mfa'), {
        'client_id': 'app_1',
        'mfa_token': 'mfa-secret-token',
        'mfa_code': '123456',
        'device_token': 'chd_known',
        'remember_device': true,
      });
      expect(await store.read(StoreKeys.deviceToken), 'chd_after_mfa');
    });

    test('without remember_device the MFA step does not ask for it', () async {
      final repo = repository((_) async => _tokens('a1', 'r1', device: {'id': 'd1', 'token': 'chd_mfa'}));
      final challenge = MfaChallenge(
        mfaToken: 't',
        email: 'ada@example.com',
        expiresAt: now.add(const Duration(minutes: 5)),
      );

      await repo.completeMfa(challenge, '123456');

      expect(sent('/api/v1/auth/login/mfa'), isNot(contains('remember_device')));
      expect(sent('/api/v1/auth/login/mfa'), isNot(contains('device_token')));
      expect(await store.read(StoreKeys.deviceToken), 'chd_mfa');
    });

    test('a refused refresh keeps the device token', () async {
      await store.write(StoreKeys.deviceToken, 'chd_known');
      final repo = repository(
        (request) async => request.url.path.endsWith('/refresh')
            ? http.Response('{"error":{"code":"invalid_refresh_token","message":"expired"}}', 401)
            : _tokens('a1', 'r1'),
      );
      await repo.signIn('ada@example.com', 'dev-password-1');

      expect(await repo.refresh(), isFalse);

      expect(store.values, {StoreKeys.deviceToken: 'chd_known'});
    });
  });

  group('password reset', () {
    test('forgot password posts the email with the client id', () async {
      final repo = repository((_) async => http.Response('', 202));

      await repo.forgotPassword(' ada@example.com ');

      expect(requests.single.url.path, '/api/v1/auth/password/forgot');
      expect(jsonDecode(requests.single.body), {'client_id': 'app_1', 'email': 'ada@example.com'});
    });

    test('reset takes the token as pasted, or out of the link in the email', () async {
      final repo = repository((_) async => http.Response('', 204));

      await repo.resetPassword(' chp_abc123 ', 'new-password-1');
      await repo.resetPassword('https://wallet.example/reset-password?token=chp_xyz789', 'new-password-1');

      expect(requests.map((r) => r.url.path), everyElement('/api/v1/auth/password/reset'));
      expect(requests.map((r) => jsonDecode(r.body)), [
        {'token': 'chp_abc123', 'new_password': 'new-password-1'},
        {'token': 'chp_xyz789', 'new_password': 'new-password-1'},
      ]);
    });

    test('an invalid reset token is reported as Chabi names it', () async {
      final repo = repository(
        (_) async => http.Response(
          '{"error":{"code":"invalid_verification_token","message":"verification token is invalid or expired"}}',
          400,
        ),
      );

      await expectLater(
        repo.resetPassword('chp_used', 'new-password-1'),
        throwsA(isA<ApiException>().having((e) => e.code, 'code', 'invalid_verification_token')),
      );
    });

    test('extractResetToken', () {
      expect(extractResetToken('chp_abc'), 'chp_abc');
      expect(extractResetToken('Your token: chp_a-b_c.'), 'chp_a-b_c');
      expect(extractResetToken('http://localhost:13080/reset?token=chp_q'), 'chp_q');
      expect(extractResetToken('  plain  '), 'plain');
    });
  });
}
