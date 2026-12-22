import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:wallet_mobile/core/config/app_config.dart';
import 'package:wallet_mobile/core/storage/key_value_store.dart';

import '../helpers/test_app.dart';

Map<String, Object?> customer(String status, {String? reason}) => {
  'id': 'c1',
  'firstName': 'Ada',
  'lastName': 'Lovelace',
  'dob': '1990-05-17T00:00:00Z',
  'status': status,
  'rejectionReason': reason,
  'documents': <Object>[],
};

const wallet = {
  'walletId': 'w1',
  'customerId': 'c1',
  'balance': 123450,
  'availableBalance': 123450,
  'currency': 'BDT',
  'version': 1,
  'openedOn': '2026-12-16T09:00:00Z',
};

void main() {
  testWidgets('a new user registers, is verified, and sees their wallet open', (tester) async {
    var customerReads = 0;
    var walletReads = 0;
    final backend = FakeBackend(
      (request) async => switch ((request.method, request.url.path)) {
        ('POST', '/api/customers') => json({'id': 'c1'}, 201),
        // The read model lags the write: first a 404, then pending, then verified.
        ('GET', '/api/customers/c1') => switch (++customerReads) {
          1 => notFound(),
          2 => json(customer('Pending')),
          _ => json(customer('Verified')),
        },
        // The wallet opens a moment after verification.
        ('GET', '/api/wallets') => ++walletReads == 1 ? notFound() : json(wallet),
        ('GET', '/api/wallets/w1') => json(wallet),
        ('GET', '/api/wallets/w1/ledger') => json([
          {'entryId': 'e1', 'postingId': 'p1', 'kind': 'TopUp', 'amount': 123450, 'createdOn': '2026-12-16T09:01:00Z'},
        ]),
        _ => notFound(),
      },
    );
    await pumpTestApp(tester, backend);

    expect(find.text('Open your wallet'), findsOneWidget);
    await tester.enterText(find.byKey(const Key('firstName')), 'Ada');
    await tester.enterText(find.byKey(const Key('lastName')), 'Lovelace');
    await tapVisible(tester, find.byKey(const Key('dob')));
    await tester.pumpAndSettle();
    await tapVisible(tester, find.text('OK'));
    await tester.pumpAndSettle();
    await tapVisible(tester, find.byKey(const Key('register')));

    await pumpUntilFound(tester, find.byKey(const Key('availableBalance')));
    await pumpUntilFound(tester, find.text('+৳1,234.50')); // the history loads on its own
    expect(find.text('৳1,234.50'), findsWidgets);
    expect(find.text('+৳1,234.50'), findsOneWidget);
    expect(find.text('Activity'), findsOneWidget);

    final body = jsonDecode(backend.where('POST', '/api/customers').single.body) as Map<String, dynamic>;
    expect(body['firstName'], 'Ada');
    expect(body['dob'], matches(RegExp(r'^\d{4}-\d{2}-\d{2}$')));
  });

  testWidgets('a rejected customer sees why', (tester) async {
    final backend = FakeBackend(
      (request) async =>
          request.url.path == '/api/customers/c1' ? json(customer('Rejected', reason: 'sanctions-match')) : notFound(),
    );
    await pumpTestApp(tester, backend, stored: {StoreKeys.customerId: 'c1'});

    await pumpUntilFound(tester, find.text('We could not verify you'));
    expect(find.text('sanctions-match'), findsOneWidget);
  });

  testWidgets('register shows KYC validation errors from the problem document', (tester) async {
    final backend = FakeBackend(
      (request) async => json({
        'title': 'One or more validation errors occurred.',
        'status': 400,
        'errors': {
          'Dob': ['Date of birth cannot be in the future.'],
        },
      }, 400),
    );
    await pumpTestApp(tester, backend);

    await tester.enterText(find.byKey(const Key('firstName')), 'Ada');
    await tester.enterText(find.byKey(const Key('lastName')), 'Lovelace');
    await tapVisible(tester, find.byKey(const Key('dob')));
    await tester.pumpAndSettle();
    await tapVisible(tester, find.text('OK'));
    await tester.pumpAndSettle();
    await tapVisible(tester, find.byKey(const Key('register')));
    await tester.pumpAndSettle();

    expect(find.text('Date of birth cannot be in the future.'), findsOneWidget);
  });

  testWidgets('with Chabi, the user signs in and then registers as a customer', (tester) async {
    final backend = FakeBackend(
      (request) async => switch (request.url.path) {
        '/api/v1/auth/login' => json({
          'data': {'access_token': 'a1', 'refresh_token': 'r1', 'expires_in': 900, 'token_type': 'Bearer'},
        }),
        // Not a customer yet.
        '/api/customers/me' => notFound(),
        _ => notFound(),
      },
    );
    await pumpTestApp(tester, backend, authMode: AuthMode.chabi);

    await tester.enterText(find.byKey(const Key('email')), 'ada@example.com');
    await tester.enterText(find.byKey(const Key('password')), 'dev-password-1');
    await tapVisible(tester, find.widgetWithText(FilledButton, 'Sign in'));
    await tester.pumpAndSettle();

    expect(find.text('Open your wallet'), findsOneWidget);
    final me = backend.where('GET', '/api/customers/me').single;
    expect(me.headers['Authorization'], 'Bearer a1');
    expect(jsonDecode(backend.where('POST', '/api/v1/auth/login').single.body)['client_id'], 'app_test');
  });

  testWidgets('with Chabi, a verified user finds their own wallet through /me', (tester) async {
    var walletReads = 0;
    final backend = FakeBackend(
      (request) async => switch ((request.method, request.url.path)) {
        ('POST', '/api/v1/auth/login') => json({
          'data': {'access_token': 'a1', 'refresh_token': 'r1', 'expires_in': 900, 'token_type': 'Bearer'},
        }),
        ('GET', '/api/customers/me') => json(customer('Verified')),
        // The wallet opens a moment after verification.
        ('GET', '/api/wallets/me') => ++walletReads == 1 ? notFound() : json(wallet),
        ('GET', '/api/wallets/w1') => json(wallet),
        ('GET', '/api/wallets/w1/ledger') => json(<Object>[]),
        _ => notFound(),
      },
    );
    await pumpTestApp(tester, backend, authMode: AuthMode.chabi);

    await tester.enterText(find.byKey(const Key('email')), 'ada@example.com');
    await tester.enterText(find.byKey(const Key('password')), 'dev-password-1');
    await tapVisible(tester, find.widgetWithText(FilledButton, 'Sign in'));
    await pumpUntilFound(tester, find.byKey(const Key('availableBalance')));

    expect(find.text('৳1,234.50'), findsWidgets);
    expect(backend.where('GET', '/api/wallets/me').first.headers['Authorization'], 'Bearer a1');
    expect(backend.where('GET', '/api/wallets'), isEmpty);
  });

  testWidgets('a wrong password is explained', (tester) async {
    final backend = FakeBackend(
      (_) async => json({
        'error': {'code': 'invalid_credentials', 'message': 'invalid email or password'},
      }, 401),
    );
    await pumpTestApp(tester, backend, authMode: AuthMode.chabi);

    await tester.enterText(find.byKey(const Key('email')), 'ada@example.com');
    await tester.enterText(find.byKey(const Key('password')), 'wrong-password');
    await tapVisible(tester, find.widgetWithText(FilledButton, 'Sign in'));
    await tester.pumpAndSettle();

    expect(find.text('Wrong email or password.'), findsOneWidget);
  });
}
