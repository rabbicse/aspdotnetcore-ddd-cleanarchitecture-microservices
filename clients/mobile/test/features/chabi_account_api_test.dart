import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:wallet_mobile/core/http/api_client.dart';
import 'package:wallet_mobile/core/http/api_exception.dart';
import 'package:wallet_mobile/features/auth/data/chabi_account_api.dart';

class _Tokens implements AccessTokenSource {
  int refreshes = 0;

  @override
  Future<String?> accessToken() async => 'a1';

  @override
  Future<bool> refresh() async {
    refreshes++;
    return true;
  }
}

http.Response _data(Object data) => http.Response(
  jsonEncode({
    'data': data,
    'meta': {'request_id': 'r1'},
  }),
  200,
);

http.Response _error(int status, String code) => http.Response(
  jsonEncode({
    'error': {'code': code, 'message': code},
    'meta': <String, Object>{},
  }),
  status,
);

const _codes = ['AAAA-BBBB-CCCC-DDDD', 'EEEE-FFFF-GGGG-HHHH'];

void main() {
  late List<http.Request> requests;
  late _Tokens tokens;

  ChabiAccountApi api(http.Response Function(http.Request) handler) {
    requests = [];
    tokens = _Tokens();
    return ChabiAccountApi(
      ApiClient(
        baseUrl: Uri.parse('http://chabi.test'),
        tokens: tokens,
        httpClient: MockClient((request) async {
          requests.add(request);
          return handler(request);
        }),
      ),
    );
  }

  Map<String, dynamic> body(http.Request request) => jsonDecode(request.body) as Map<String, dynamic>;

  test('reads the MFA status with the user token', () async {
    final status = await api(
      (_) => _data({
        'enabled': true,
        'enabled_at': '2026-12-18T09:00:00Z',
        'recovery_codes_left': 9,
        'webauthn_credentials': 0,
      }),
    ).mfaStatus();

    expect(requests.single.method, 'GET');
    expect(requests.single.url.path, '/api/v1/users/me/mfa');
    expect(requests.single.headers['Authorization'], 'Bearer a1');
    expect(status.enabled, isTrue);
    expect(status.recoveryCodesLeft, 9);
    expect(status.enabledAt, DateTime.utc(2026, 12, 18, 9));
  });

  test('enrols TOTP: password, then a code, then the recovery codes', () async {
    final client = api(
      (request) => switch (request.url.path) {
        '/api/v1/users/me/mfa/totp' => _data({
          'secret': 'JBSWY3DPEHPK3PXP',
          'otpauth_uri': 'otpauth://totp/Wallet:ada%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=Wallet',
          'expires_in': 600,
        }),
        '/api/v1/users/me/mfa/totp/confirm' => _data({'recovery_codes': _codes}),
        _ => _error(404, 'not_found'),
      },
    );

    final setup = await client.beginTotp(password: 'dev-password-1');
    final codes = await client.confirmTotp(code: '123456');

    expect(body(requests[0]), {'password': 'dev-password-1'});
    expect(setup.secret, 'JBSWY3DPEHPK3PXP');
    expect(setup.otpauthUri, startsWith('otpauth://totp/'));
    expect(setup.expiresIn, const Duration(minutes: 10));
    expect(setup.toString(), isNot(contains('JBSWY3DPEHPK3PXP')));
    // Chabi's confirm field is `mfa_code` (handlers_mfa.go), not `code`.
    expect(body(requests[1]), {'mfa_code': '123456'});
    expect(codes, _codes);
  });

  test('regenerates recovery codes and turns MFA off with password and code', () async {
    final client = api(
      (request) =>
          request.url.path.endsWith('/recovery-codes') ? _data({'recovery_codes': _codes}) : http.Response('', 204),
    );

    expect(await client.regenerateRecoveryCodes(password: 'pw-12345678', code: 'AAAA-BBBB-CCCC-DDDD'), _codes);
    await client.disableMfa(password: 'pw-12345678', code: '654321');

    expect(requests.map((r) => r.url.path), ['/api/v1/users/me/mfa/recovery-codes', '/api/v1/users/me/mfa/disable']);
    expect(body(requests[0]), {'password': 'pw-12345678', 'mfa_code': 'AAAA-BBBB-CCCC-DDDD'});
    expect(body(requests[1]), {'password': 'pw-12345678', 'mfa_code': '654321'});
  });

  test('changes the password', () async {
    await api(
      (_) => http.Response('', 204),
    ).changePassword(currentPassword: 'old-password', newPassword: 'new-password-1');

    expect(requests.single.url.path, '/api/v1/users/me/password');
    expect(body(requests.single), {'current_password': 'old-password', 'new_password': 'new-password-1'});
  });

  test('a wrong password or code is a 401 that is neither refreshed nor sent twice', () async {
    for (final code in ['invalid_credentials', 'invalid_mfa_code']) {
      final client = api((_) => _error(401, code));

      await expectLater(
        client.changePassword(currentPassword: 'wrong', newPassword: 'new-password-1'),
        throwsA(isA<ApiException>().having((e) => e.code, 'code', code)),
      );
      expect(requests, hasLength(1));
      expect(tokens.refreshes, 0);
    }
  });

  test('an expired access token is refreshed once and the call retried', () async {
    var calls = 0;
    final client = api(
      (_) => ++calls == 1 ? _error(401, 'invalid_token') : _data({'enabled': false, 'recovery_codes_left': 0}),
    );

    final status = await client.mfaStatus();

    expect(status.enabled, isFalse);
    expect(requests, hasLength(2));
    expect(tokens.refreshes, 1);
  });

  test('MFA unavailable on the server is reported by its code', () async {
    await expectLater(
      api((_) => _error(403, 'mfa_unavailable')).beginTotp(password: 'pw-12345678'),
      throwsA(isA<ApiException>().having((e) => e.code, 'code', 'mfa_unavailable')),
    );
  });
}
