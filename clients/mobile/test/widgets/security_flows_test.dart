import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:wallet_mobile/core/config/app_config.dart';
import 'package:wallet_mobile/core/storage/key_value_store.dart';
import 'package:wallet_mobile/features/security/presentation/security_screen.dart';

import '../helpers/test_app.dart';

final _signedIn = {
  StoreKeys.session: jsonEncode({
    'accessToken': 'a1',
    'refreshToken': 'r1',
    'expiresAt': '2100-01-01T00:00:00.000Z',
    'email': 'ada@example.com',
  }),
};

const _tokens = {
  'data': {'access_token': 'a1', 'refresh_token': 'r1', 'expires_in': 900, 'token_type': 'Bearer'},
};

const _recoveryCodes = [
  'AAAA-BBBB-CCCC-DDDD',
  'EEEE-FFFF-GGGG-HHHH',
  'IIII-JJJJ-KKKK-LLLL',
  'MMMM-NNNN-OOOO-PPPP',
  'QQQQ-RRRR-SSSS-TTTT',
  'UUUU-VVVV-WWWW-XXXX',
  'YYYY-ZZZZ-2222-3333',
  '4444-5555-6666-7777',
  'AAAA-2222-BBBB-3333',
  'CCCC-4444-DDDD-5555',
];

http.Response chabiError(int status, String code) => json({
  'error': {'code': code, 'message': code},
  'meta': <String, Object>{},
}, status);

http.Response mfaStatus({required bool enabled, int left = 0}) => json({
  'data': {'enabled': enabled, 'recovery_codes_left': left, 'webauthn_credentials': 0},
});

Map<String, Object?> rejectedCustomer() => {
  'id': 'c1',
  'firstName': 'Ada',
  'lastName': 'Lovelace',
  'dob': '1990-05-17T00:00:00Z',
  'status': 'Rejected',
  'rejectionReason': 'sanctions-match',
  'documents': <Object>[],
};

Map<String, dynamic> body(http.Request request) => jsonDecode(request.body) as Map<String, dynamic>;

Future<void> tapKey(WidgetTester tester, String key) async {
  await tester.ensureVisible(find.byKey(Key(key)));
  await tester.pump(); // lay out at the new scroll offset before tapping
  await tester.tap(find.byKey(Key(key)));
  await tester.pumpAndSettle();
}

void main() {
  group('sign-in with MFA', () {
    testWidgets('asks for a code after the password, explains a wrong one, then signs in', (tester) async {
      final backend = FakeBackend(
        (request) async => switch (request.url.path) {
          '/api/v1/auth/login' => json({
            'error': {
              'code': 'mfa_required',
              'message': 'a second step is required',
              'details': {'mfa_token': 'mfa-t1', 'expires_in': '300'},
            },
          }, 401),
          '/api/v1/auth/login/mfa' =>
            body(request)['mfa_code'] == '123456' ? json(_tokens) : chabiError(401, 'invalid_mfa_code'),
          _ => notFound(),
        },
      );
      await pumpTestApp(tester, backend, authMode: AuthMode.chabi);

      await tester.enterText(find.byKey(const Key('email')), 'ada@example.com');
      await tester.enterText(find.byKey(const Key('password')), 'dev-password-1');
      await tapKey(tester, 'submit');

      expect(find.text('Two-step verification'), findsOneWidget);
      expect(find.byKey(const Key('password')), findsNothing);
      expect(find.textContaining('mfa-t1'), findsNothing);

      await tester.enterText(find.byKey(const Key('mfaCode')), '000000');
      await tapKey(tester, 'submit');
      expect(find.text('That code is wrong or was already used.'), findsOneWidget);

      await tester.enterText(find.byKey(const Key('mfaCode')), '123456');
      await tapKey(tester, 'submit');

      expect(find.text('Open your wallet'), findsOneWidget);
      final second = backend.where('POST', '/api/v1/auth/login/mfa').last;
      expect(body(second), {'client_id': 'app_test', 'mfa_token': 'mfa-t1', 'mfa_code': '123456'});
      expect(backend.where('GET', '/api/customers/me').first.headers['Authorization'], 'Bearer a1');
    });

    testWidgets('"Remember this device" sends remember_device with the stored device token', (tester) async {
      final store = InMemoryKeyValueStore({StoreKeys.deviceToken: 'chd_phone'});
      final backend = FakeBackend(
        (request) async => switch (request.url.path) {
          '/api/v1/auth/login' => json({
            'error': {
              'code': 'mfa_required',
              'message': 'a second step is required',
              'details': {'mfa_token': 'mfa-t1', 'expires_in': '300'},
            },
          }, 401),
          '/api/v1/auth/login/mfa' => json({
            'data': {
              ..._tokens['data']!,
              'device': {'id': 'd1'},
            },
          }),
          _ => notFound(),
        },
      );
      await pumpTestApp(tester, backend, authMode: AuthMode.chabi, store: store);

      await tester.enterText(find.byKey(const Key('email')), 'ada@example.com');
      await tester.enterText(find.byKey(const Key('password')), 'dev-password-1');
      await tapKey(tester, 'submit');
      expect(body(backend.where('POST', '/api/v1/auth/login').single)['device_token'], 'chd_phone');

      final checkbox = find.byKey(const Key('rememberDevice'));
      expect(checkbox, findsOneWidget);
      expect(find.text('Remember this device'), findsOneWidget);
      expect(tester.widget<CheckboxListTile>(checkbox).value, isFalse);
      await tapKey(tester, 'rememberDevice');
      expect(tester.widget<CheckboxListTile>(checkbox).value, isTrue);

      await tester.enterText(find.byKey(const Key('mfaCode')), '123456');
      await tapKey(tester, 'submit');

      expect(find.text('Open your wallet'), findsOneWidget);
      expect(body(backend.where('POST', '/api/v1/auth/login/mfa').single), {
        'client_id': 'app_test',
        'mfa_token': 'mfa-t1',
        'mfa_code': '123456',
        'device_token': 'chd_phone',
        'remember_device': true,
      });
      expect(store.values[StoreKeys.deviceToken], 'chd_phone');
    });

    testWidgets('an expired challenge goes back to the password', (tester) async {
      final backend = FakeBackend(
        (request) async => switch (request.url.path) {
          '/api/v1/auth/login' => json({
            'error': {
              'code': 'mfa_required',
              'message': 'a second step is required',
              'details': {'mfa_token': 'mfa-t1', 'expires_in': '300'},
            },
          }, 401),
          _ => chabiError(401, 'invalid_mfa_token'),
        },
      );
      await pumpTestApp(tester, backend, authMode: AuthMode.chabi);

      await tester.enterText(find.byKey(const Key('email')), 'ada@example.com');
      await tester.enterText(find.byKey(const Key('password')), 'dev-password-1');
      await tapKey(tester, 'submit');
      await tester.enterText(find.byKey(const Key('mfaCode')), '123456');
      await tapKey(tester, 'submit');

      expect(find.text('That took too long. Enter your password again.'), findsOneWidget);
      expect(find.byKey(const Key('password')), findsOneWidget);
    });
  });

  testWidgets('forgot password: request the email, paste the token, set a new password', (tester) async {
    final backend = FakeBackend(
      (request) async => switch (request.url.path) {
        '/api/v1/auth/password/forgot' => http.Response('', 202),
        '/api/v1/auth/password/reset' => http.Response('', 204),
        _ => notFound(),
      },
    );
    await pumpTestApp(tester, backend, authMode: AuthMode.chabi);

    await tester.enterText(find.byKey(const Key('email')), 'ada@example.com');
    await tapKey(tester, 'forgotPassword');
    expect(find.text('Reset password'), findsOneWidget);
    await tapKey(tester, 'sendReset');
    expect(find.byKey(const Key('resetSent')), findsOneWidget);
    expect(body(backend.where('POST', '/api/v1/auth/password/forgot').single), {
      'client_id': 'app_test',
      'email': 'ada@example.com',
    });

    await tapKey(tester, 'haveToken');
    await tester.enterText(find.byKey(const Key('resetToken')), 'http://localhost/reset?token=chp_abc');
    await tester.enterText(find.byKey(const Key('newPassword')), 'new-password-1');
    await tester.enterText(find.byKey(const Key('confirmPassword')), 'new-password-2');
    await tapKey(tester, 'resetPassword');
    expect(find.text('The passwords do not match.'), findsOneWidget);

    await tester.enterText(find.byKey(const Key('confirmPassword')), 'new-password-1');
    await tapKey(tester, 'resetPassword');

    expect(find.byKey(const Key('email')), findsOneWidget);
    expect(find.text('Password changed. Sign in with your new password.'), findsOneWidget);
    expect(body(backend.where('POST', '/api/v1/auth/password/reset').single), {
      'token': 'chp_abc',
      'new_password': 'new-password-1',
    });
  });

  group('Security screen', () {
    testWidgets('turns on TOTP: QR code and key, a code, then the recovery codes once', (tester) async {
      var enabled = false;
      final backend = FakeBackend(
        (request) async => switch ((request.method, request.url.path)) {
          ('GET', '/api/v1/users/me/mfa') => mfaStatus(enabled: enabled, left: enabled ? 10 : 0),
          ('POST', '/api/v1/users/me/mfa/totp') => json({
            'data': {
              'secret': 'JBSWY3DPEHPK3PXP',
              'otpauth_uri': 'otpauth://totp/Wallet:ada%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=Wallet',
              'expires_in': 600,
            },
          }),
          ('POST', '/api/v1/users/me/mfa/totp/confirm') => () {
            enabled = true;
            return json({
              'data': {'recovery_codes': _recoveryCodes},
            });
          }(),
          _ => notFound(),
        },
      );
      await pumpTestApp(tester, backend, authMode: AuthMode.chabi, stored: _signedIn, child: const SecurityScreen());

      expect(find.text('ada@example.com'), findsOneWidget);
      expect(find.byKey(const Key('mfaOff')), findsOneWidget);
      await tapKey(tester, 'turnOnMfa');
      await tester.enterText(find.byKey(const Key('confirmCurrentPassword')), 'dev-password-1');
      await tapKey(tester, 'confirmCredentials');

      expect(find.byKey(const Key('totpQr')), findsOneWidget);
      expect(find.text('JBSW Y3DP EHPK 3PXP'), findsOneWidget);
      expect(body(backend.where('POST', '/api/v1/users/me/mfa/totp').single), {'password': 'dev-password-1'});
      expect(backend.where('POST', '/api/v1/users/me/mfa/totp').single.headers['Authorization'], 'Bearer a1');

      await tester.enterText(find.byKey(const Key('totpCode')), '12345');
      await tapKey(tester, 'confirmTotp');
      expect(find.text('Enter the 6 digits.'), findsOneWidget);
      await tester.enterText(find.byKey(const Key('totpCode')), '123456');
      await tapKey(tester, 'confirmTotp');

      expect(find.text('Two-step verification is on.'), findsOneWidget);
      expect(find.textContaining('AAAA-BBBB-CCCC-DDDD'), findsOneWidget);
      expect(body(backend.where('POST', '/api/v1/users/me/mfa/totp/confirm').single), {'mfa_code': '123456'});

      await tapKey(tester, 'recoveryCodesDone');
      expect(find.byKey(const Key('mfaOn')), findsOneWidget);
      expect(find.textContaining('10 recovery codes left'), findsOneWidget);
    });

    testWidgets('a wrong password at the start is explained', (tester) async {
      final backend = FakeBackend(
        (request) async => switch ((request.method, request.url.path)) {
          ('GET', '/api/v1/users/me/mfa') => mfaStatus(enabled: false),
          ('POST', '/api/v1/users/me/mfa/totp') => chabiError(401, 'invalid_credentials'),
          _ => notFound(),
        },
      );
      await pumpTestApp(tester, backend, authMode: AuthMode.chabi, stored: _signedIn, child: const SecurityScreen());

      await tapKey(tester, 'turnOnMfa');
      await tester.enterText(find.byKey(const Key('confirmCurrentPassword')), 'wrong-password');
      await tapKey(tester, 'confirmCredentials');

      expect(find.text('Wrong password.'), findsOneWidget);
      // Not refreshed and sent again: a wrong password counts towards the lock.
      expect(backend.where('POST', '/api/v1/users/me/mfa/totp'), hasLength(1));
      expect(backend.where('POST', '/api/v1/auth/refresh'), isEmpty);
    });

    testWidgets('new recovery codes, then turning MFA off, need the password and a code', (tester) async {
      var enabled = true;
      final backend = FakeBackend(
        (request) async => switch ((request.method, request.url.path)) {
          ('GET', '/api/v1/users/me/mfa') => mfaStatus(enabled: enabled, left: 3),
          ('POST', '/api/v1/users/me/mfa/recovery-codes') => json({
            'data': {'recovery_codes': _recoveryCodes},
          }),
          ('POST', '/api/v1/users/me/mfa/disable') => () {
            enabled = false;
            return http.Response('', 204);
          }(),
          _ => notFound(),
        },
      );
      await pumpTestApp(tester, backend, authMode: AuthMode.chabi, stored: _signedIn, child: const SecurityScreen());
      expect(find.textContaining('3 recovery codes left'), findsOneWidget);

      await tapKey(tester, 'newRecoveryCodes');
      await tester.enterText(find.byKey(const Key('confirmCurrentPassword')), 'dev-password-1');
      await tester.enterText(find.byKey(const Key('confirmMfaCode')), '654321');
      await tapKey(tester, 'confirmCredentials');
      expect(find.textContaining('CCCC-4444-DDDD-5555'), findsOneWidget);
      expect(body(backend.where('POST', '/api/v1/users/me/mfa/recovery-codes').single), {
        'password': 'dev-password-1',
        'mfa_code': '654321',
      });
      await tapKey(tester, 'recoveryCodesDone');

      await tapKey(tester, 'turnOffMfa');
      await tester.enterText(find.byKey(const Key('confirmCurrentPassword')), 'dev-password-1');
      await tester.enterText(find.byKey(const Key('confirmMfaCode')), 'AAAA-BBBB-CCCC-DDDD');
      await tapKey(tester, 'confirmCredentials');

      expect(find.byKey(const Key('mfaOff')), findsOneWidget);
      expect(body(backend.where('POST', '/api/v1/users/me/mfa/disable').single)['mfa_code'], 'AAAA-BBBB-CCCC-DDDD');
    });

    testWidgets('changes the password', (tester) async {
      final backend = FakeBackend(
        (request) async => switch ((request.method, request.url.path)) {
          ('GET', '/api/v1/users/me/mfa') => mfaStatus(enabled: false),
          ('POST', '/api/v1/users/me/password') =>
            body(request)['current_password'] == 'dev-password-1'
                ? http.Response('', 204)
                : chabiError(401, 'invalid_credentials'),
          _ => notFound(),
        },
      );
      await pumpTestApp(tester, backend, authMode: AuthMode.chabi, stored: _signedIn, child: const SecurityScreen());

      await tapKey(tester, 'changePassword');
      await tester.enterText(find.byKey(const Key('currentPassword')), 'not-my-password');
      await tester.enterText(find.byKey(const Key('newPassword')), 'new-password-1');
      await tester.enterText(find.byKey(const Key('confirmPassword')), 'new-password-1');
      await tapKey(tester, 'savePassword');
      expect(find.text('Wrong password.'), findsOneWidget);

      await tester.enterText(find.byKey(const Key('currentPassword')), 'dev-password-1');
      await tapKey(tester, 'savePassword');

      expect(find.text('Password changed. Your other devices are signed out.'), findsOneWidget);
      expect(body(backend.where('POST', '/api/v1/users/me/password').last), {
        'current_password': 'dev-password-1',
        'new_password': 'new-password-1',
      });
    });

    testWidgets('the app-lock switch asks the device before it turns on', (tester) async {
      final store = InMemoryKeyValueStore(_signedIn);
      final authenticator = FakeDeviceAuthenticator();
      final backend = FakeBackend((_) async => mfaStatus(enabled: false));
      await pumpTestApp(
        tester,
        backend,
        authMode: AuthMode.chabi,
        store: store,
        authenticator: authenticator,
        child: const SecurityScreen(),
      );

      await tapKey(tester, 'appLockSwitch');
      expect(authenticator.prompts, 1);
      expect(store.values[StoreKeys.appLock], 'on');
      expect(tester.widget<SwitchListTile>(find.byKey(const Key('appLockSwitch'))).value, isTrue);

      await tapKey(tester, 'appLockSwitch');
      expect(store.values.containsKey(StoreKeys.appLock), isFalse);
    });
  });

  group('the app', () {
    FakeBackend home() => FakeBackend(
      (request) async => switch ((request.method, request.url.path)) {
        ('GET', '/api/customers/me') || ('GET', '/api/customers/c1') => json(rejectedCustomer()),
        ('GET', '/api/v1/users/me/mfa') => mfaStatus(enabled: false),
        ('POST', '/api/v1/auth/logout') => http.Response('', 204),
        _ => notFound(),
      },
    );

    testWidgets('opens Security from the account menu and signs out from there', (tester) async {
      await pumpTestApp(tester, home(), authMode: AuthMode.chabi, stored: _signedIn);
      await pumpUntilFound(tester, find.text('We could not verify you'));

      await tapKey(tester, 'accountMenu');
      await tester.tap(find.text('Security'));
      await tester.pumpAndSettle();
      expect(find.byKey(const Key('mfaOff')), findsOneWidget);

      await tapKey(tester, 'signOut');
      expect(find.byKey(const Key('email')), findsOneWidget);
      expect(find.byType(SecurityScreen), findsNothing);
    });

    testWidgets('with the app lock on: locked at launch and again after time in the background', (tester) async {
      var now = DateTime.utc(2026, 12, 18, 9);
      final authenticator = FakeDeviceAuthenticator(result: false);
      await pumpTestApp(
        tester,
        home(),
        authMode: AuthMode.chabi,
        stored: {..._signedIn, StoreKeys.appLock: 'on'},
        authenticator: authenticator,
        clock: () => now,
      );

      // Asked at once; cancelled, so it stays locked.
      expect(find.text('Digital Wallet is locked'), findsOneWidget);
      expect(authenticator.prompts, 1);
      expect(find.text('Not unlocked. Try again.'), findsOneWidget);

      authenticator.result = true;
      await tester.tap(find.byKey(const Key('unlock')));
      await pumpUntilFound(tester, find.text('We could not verify you'));
      expect(find.text('Digital Wallet is locked'), findsNothing);

      Future<void> background(Duration away) async {
        for (final state in [AppLifecycleState.inactive, AppLifecycleState.hidden, AppLifecycleState.paused]) {
          tester.binding.handleAppLifecycleStateChanged(state);
        }
        now = now.add(away);
        for (final state in [AppLifecycleState.hidden, AppLifecycleState.inactive, AppLifecycleState.resumed]) {
          tester.binding.handleAppLifecycleStateChanged(state);
        }
        await tester.pumpAndSettle();
      }

      await background(const Duration(seconds: 30));
      expect(find.text('Digital Wallet is locked'), findsNothing);

      authenticator.result = false;
      await background(const Duration(minutes: 3));
      expect(find.text('Digital Wallet is locked'), findsOneWidget);
      expect(authenticator.prompts, 3);
    });

    testWidgets('without login there is no account menu and no lock', (tester) async {
      final authenticator = FakeDeviceAuthenticator();
      await pumpTestApp(
        tester,
        FakeBackend((_) async => notFound()),
        stored: {StoreKeys.appLock: 'on'},
        authenticator: authenticator,
      );

      expect(find.text('Open your wallet'), findsOneWidget);
      expect(find.text('Digital Wallet is locked'), findsNothing);
      expect(authenticator.prompts, 0);
    });
  });
}
