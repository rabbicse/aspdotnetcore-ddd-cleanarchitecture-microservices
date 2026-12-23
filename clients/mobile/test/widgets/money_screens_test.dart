import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:wallet_mobile/features/notifications/presentation/notifications_screen.dart';
import 'package:wallet_mobile/features/wallet/domain/wallet_models.dart';
import 'package:wallet_mobile/features/wallet/presentation/top_up_screen.dart';
import 'package:wallet_mobile/features/wallet/presentation/transfer_screen.dart';
import 'package:wallet_mobile/features/wallet/presentation/withdraw_screen.dart';

import '../helpers/test_app.dart';

const _wallet = Wallet(
  walletId: 'w1',
  customerId: 'c1',
  balance: 500000,
  availableBalance: 500000,
  currency: 'BDT',
  version: 1,
);

void main() {
  testWidgets('top-up: a retry after a server error reuses the Idempotency-Key', (tester) async {
    var attempts = 0;
    final backend = FakeBackend(
      (request) async => request.method == 'GET'
          ? json({'topUpId': 't1', 'walletId': 'w1', 'amount': 123450, 'currency': 'BDT', 'status': 'Completed'})
          : ++attempts == 1
          ? json({'title': 'Service Unavailable', 'status': 503}, 503)
          : json({'topUpId': 't1', 'status': 'Pending'}, 202),
    );
    await pumpTestApp(tester, backend, child: const TopUpScreen(walletId: 'w1'));

    await tester.enterText(find.byKey(const Key('amount')), '1,234.50');
    await tapVisible(tester, find.byKey(const Key('submit')));
    await tester.pumpAndSettle();
    expect(find.text('Service Unavailable'), findsOneWidget);
    expect(find.text('Try again'), findsOneWidget);

    await tapVisible(tester, find.byKey(const Key('submit')));
    await tester.pumpAndSettle();

    final topUps = backend.where('POST', '/api/wallets/w1/top-ups').toList();
    expect(topUps, hasLength(2));
    expect(jsonDecode(topUps.first.body), {'amount': 123450});
    expect(topUps.first.headers['Idempotency-Key'], isNotEmpty);
    expect(topUps.last.headers['Idempotency-Key'], topUps.first.headers['Idempotency-Key']);
    // 202 Pending, then the screen reads the top-up until the card gateway's answer is applied.
    expect(backend.where('GET', '/api/top-ups/t1'), isNotEmpty);
  });

  testWidgets('top-up refuses an amount that is not money', (tester) async {
    final backend = FakeBackend((_) async => notFound());
    await pumpTestApp(tester, backend, child: const TopUpScreen(walletId: 'w1'));

    await tester.enterText(find.byKey(const Key('amount')), '0');
    await tapVisible(tester, find.byKey(const Key('submit')));
    await tester.pumpAndSettle();

    expect(find.textContaining('Enter an amount'), findsOneWidget);
    expect(backend.requests, isEmpty);
  });

  testWidgets('transfer: finds the recipient wallet, starts the transfer and follows it to Completed', (tester) async {
    var polls = 0;
    final backend = FakeBackend(
      (request) async => switch ((request.method, request.url.path)) {
        ('GET', '/api/wallets') => json({
          'walletId': 'w2',
          'customerId': 'c2',
          'balance': 0,
          'availableBalance': 0,
          'currency': 'BDT',
          'version': 1,
        }),
        ('POST', '/api/transfers') => json({'transferId': 'tr1', 'status': 'Screening'}, 202),
        ('GET', '/api/transfers/tr1') => json({
          'transferId': 'tr1',
          'fromWalletId': 'w1',
          'toWalletId': 'w2',
          'amount': 2500,
          'currency': 'BDT',
          'status': ++polls < 3 ? 'Screening' : 'Completed',
        }),
        _ => notFound(),
      },
    );
    await pumpTestApp(tester, backend, child: const TransferScreen(fromWallet: _wallet));

    expect(find.byKey(const Key('transferLimit')), findsOneWidget);
    expect(find.textContaining('Up to ৳50,000.00 per transfer'), findsOneWidget);
    await tester.enterText(find.byKey(const Key('recipient')), 'c2');
    await tester.enterText(find.byKey(const Key('amount')), '25');
    await tapVisible(tester, find.byKey(const Key('submit')));
    await tester.pumpAndSettle();

    // The confirmation step: amount and recipient, nothing sent yet.
    expect(find.text('Send ৳25.00?'), findsOneWidget);
    expect(find.text('c2'), findsWidgets);
    expect(find.text('w2'), findsOneWidget);
    expect(find.byKey(const Key('confirmWarning')), findsNothing);
    expect(backend.where('POST', '/api/transfers'), isEmpty);
    await tapVisible(tester, find.byKey(const Key('confirm')));

    await pumpUntilFound(tester, find.text('Transfer completed'));
    await tester.pumpAndSettle(); // the confirmation dialog has faded out
    expect(find.text('৳25.00'), findsOneWidget);
    final post = backend.where('POST', '/api/transfers').single;
    expect(jsonDecode(post.body), {'fromWalletId': 'w1', 'toWalletId': 'w2', 'amount': 2500});
    expect(post.headers['Idempotency-Key'], isNotEmpty);
  });

  testWidgets('transfer: not enough money is a clear message', (tester) async {
    final backend = FakeBackend(
      (request) async => request.method == 'POST'
          ? json({'title': 'Conflict', 'status': 409}, 409)
          : json({'walletId': 'w2', 'customerId': 'c2', 'balance': 0, 'availableBalance': 0}),
    );
    await pumpTestApp(tester, backend, child: const TransferScreen(fromWallet: _wallet));

    await tester.enterText(find.byKey(const Key('recipient')), 'c2');
    await tester.enterText(find.byKey(const Key('amount')), '25');
    await tapVisible(tester, find.byKey(const Key('submit')));
    await tester.pumpAndSettle();
    await tapVisible(tester, find.byKey(const Key('confirm')));
    await tester.pumpAndSettle();

    expect(find.text('Not enough money available.'), findsOneWidget);
  });

  testWidgets('withdrawal: a declined payout shows the failure and the released hold', (tester) async {
    final backend = FakeBackend(
      (request) async => request.method == 'POST'
          ? json({'withdrawalId': 'wd1', 'status': 'PayoutPending'}, 202)
          : json({
              'withdrawalId': 'wd1',
              'walletId': 'w1',
              'amount': 100000,
              'currency': 'BDT',
              'status': 'Failed',
              'failureReason': 'The bank declined the payout.',
            }),
    );
    await pumpTestApp(tester, backend, child: const WithdrawScreen(wallet: _wallet));

    await tester.enterText(find.byKey(const Key('bankRef')), 'FAIL-001');
    await tester.enterText(find.byKey(const Key('amount')), '1000');
    await tapVisible(tester, find.byKey(const Key('submit')));
    await tester.pumpAndSettle();
    expect(find.text('Withdraw ৳1,000.00?'), findsOneWidget);
    expect(find.text('FAIL-001'), findsWidgets);
    await tapVisible(tester, find.byKey(const Key('confirm')));

    await pumpUntilFound(tester, find.text('Withdrawal failed'));
    expect(find.textContaining('The bank declined the payout.'), findsOneWidget);
    expect(find.textContaining('available again'), findsOneWidget);
    expect(jsonDecode(backend.where('POST', '/api/withdrawals').single.body)['bankAccountRef'], 'FAIL-001');
  });

  testWidgets('inbox lists the customer\'s messages', (tester) async {
    final backend = FakeBackend(
      (request) async => json([
        {
          'id': 'm1',
          'subject': 'Welcome to your wallet',
          'body': 'Your wallet is open.',
          'createdOn': '2026-12-16T09:00:00Z',
        },
      ]),
    );
    await pumpTestApp(
      tester,
      backend,
      child: const Scaffold(body: NotificationsScreen(customerId: 'c1')),
    );

    expect(find.text('Welcome to your wallet'), findsOneWidget);
    expect(backend.requests.single.url.queryParameters['to'], 'customer-c1@wallet.example');
  });
}
