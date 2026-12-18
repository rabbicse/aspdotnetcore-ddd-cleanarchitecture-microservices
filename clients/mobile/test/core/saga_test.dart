import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:wallet_mobile/core/saga/saga.dart';
import 'package:wallet_mobile/core/ui/saga_line.dart';
import 'package:wallet_mobile/core/ui/theme.dart';
import 'package:wallet_mobile/features/onboarding/domain/customer.dart';
import 'package:wallet_mobile/features/onboarding/domain/kyc_saga.dart';
import 'package:wallet_mobile/features/wallet/domain/live_operation.dart';
import 'package:wallet_mobile/features/wallet/domain/wallet_models.dart';
import 'package:wallet_mobile/features/wallet/domain/wallet_sagas.dart';

Customer _customer(KycStatus status, {String? reason}) =>
    Customer(id: 'c1', firstName: 'Ada', lastName: 'Lovelace', status: status, rejectionReason: reason);

TopUp _topUp(String status, {String? reason, DateTime? at}) =>
    TopUp(topUpId: 't1', walletId: 'w1', amount: 1000, status: status, declineReason: reason, updatedOn: at);

Transfer _transfer(String status, {String from = 'w1', String to = 'w2', String? reason, DateTime? at}) => Transfer(
  transferId: 'tr-$status',
  fromWalletId: from,
  toWalletId: to,
  amount: 2500,
  status: status,
  rejectionReason: reason,
  createdOn: at,
);

Withdrawal _withdrawal(String status, {String? reason, DateTime? at}) => Withdrawal(
  withdrawalId: 'wd-$status',
  walletId: 'w1',
  amount: 5000,
  status: status,
  failureReason: reason,
  createdOn: at,
);

void main() {
  group('KYC line', () {
    test('Registered while the read model catches up, then Screening while pending', () {
      expect(kycSaga(null).stations, ['Registered', 'Screening', 'Verified']);
      expect(kycSaga(null).currentStation, 'Registered');
      expect(kycSaga(null).outcome, SagaOutcome.moving);
      expect(kycSaga(_customer(KycStatus.pending)).currentStation, 'Screening');
      expect(kycSaga(_customer(KycStatus.unknown)).currentStation, 'Screening');
    });

    test('Verified arrives; Rejected is suspended with the reason and no release branch', () {
      final verified = kycSaga(_customer(KycStatus.verified));
      expect(verified.currentStation, 'Verified');
      expect(verified.outcome, SagaOutcome.arrived);

      final rejected = kycSaga(_customer(KycStatus.rejected, reason: 'sanctions-match'));
      expect(rejected.stations, ['Registered', 'Screening', 'Rejected']);
      expect(rejected.currentStation, 'Rejected');
      expect(rejected.outcome, SagaOutcome.suspended);
      expect(rejected.reason, 'sanctions-match');
      expect(rejected.branch, isNull);
      expect(rejected.line, TransitLine.identity);
    });
  });

  group('top-up line', () {
    test('Pending is Charging; Completed arrives at Credited; Declined is suspended', () {
      expect(topUpSaga(_topUp('Pending')).currentStation, 'Charging');
      expect(topUpSaga(_topUp('Completed')).currentStation, 'Credited');
      expect(topUpSaga(_topUp('Completed')).outcome, SagaOutcome.arrived);
      final declined = topUpSaga(_topUp('Declined', reason: 'card-declined'));
      expect(declined.stations.last, 'Declined');
      expect(declined.outcome, SagaOutcome.suspended);
      expect(declined.reason, 'card-declined');
      expect(declined.branch, isNull, reason: 'a top-up holds nothing, so nothing is released');
      expect(declined.line, TransitLine.moneyIn);
    });
  });

  group('transfer line', () {
    test('Screening, then Posted; a rejection branches to Released', () {
      final screening = transferSaga(_transfer('Screening'));
      expect(screening.stations, ['Requested', 'Held', 'Screening', 'Posted']);
      expect(screening.currentStation, 'Screening');
      expect(screening.outcome, SagaOutcome.moving);
      expect(transferSaga(_transfer('Completed')).currentStation, 'Posted');

      final rejected = transferSaga(_transfer('Rejected', reason: 'amount-over-limit'));
      expect(rejected.currentStation, 'Rejected');
      expect(rejected.outcome, SagaOutcome.suspended);
      expect(rejected.branch, 'Released');
      expect(rejected.reason, 'amount-over-limit');
    });

    test('sent rides the transfer line, received the money-in line', () {
      expect(transferSaga(_transfer('Completed'), walletId: 'w1').line, TransitLine.transfer);
      expect(transferSaga(_transfer('Completed'), walletId: 'w2').line, TransitLine.moneyIn);
      expect(transferSaga(_transfer('Completed')).line, TransitLine.transfer);
    });
  });

  group('withdrawal line', () {
    test('PayoutPending is Paying out, then Paid; a failure branches to Released', () {
      expect(withdrawalSaga(_withdrawal('PayoutPending')).currentStation, 'Paying out');
      expect(withdrawalSaga(_withdrawal('Completed')).currentStation, 'Paid');
      final failed = withdrawalSaga(_withdrawal('Failed', reason: 'bank-declined'));
      expect(failed.stations, ['Requested', 'Held', 'Paying out', 'Failed']);
      expect(failed.outcome, SagaOutcome.suspended);
      expect(failed.branch, 'Released');
      expect(failed.line, TransitLine.withdrawal);
    });
  });

  test('the planned routes have not departed', () {
    expect(plannedTransfer.current, -1);
    expect(plannedTransfer.currentStation, isNull);
    expect(plannedKyc.describe(), contains('not departed'));
  });

  test('describe() reads the line for screen readers', () {
    expect(
      transferSaga(_transfer('Rejected', reason: 'amount-over-limit')).describe(),
      'Transfer line, at Rejected, station 4 of 4, suspended, reason amount-over-limit, branched to Released',
    );
    expect(topUpSaga(_topUp('Pending')).describe(), 'Money in line, at Charging, station 2 of 3, moving');
  });

  group('live line', () {
    final early = DateTime.utc(2026, 12, 18, 9);
    final late = DateTime.utc(2026, 12, 18, 10);

    test('nothing to show without operations', () {
      expect(pickLiveOperation(walletId: 'w1'), isNull);
    });

    test('the newest operation in flight wins over a newer finished one', () {
      final op = pickLiveOperation(
        walletId: 'w1',
        transfers: [
          _transfer('Completed', at: late),
          _transfer('Screening', at: early),
        ],
        withdrawals: [_withdrawal('Failed', at: late)],
      );
      expect(op!.id, 'tr-Screening');
      expect(op.inFlight, isTrue);
      expect(op.label, 'Transfer');
    });

    test('with nothing in flight, the newest finished one shows its terminus', () {
      final op = pickLiveOperation(
        walletId: 'w1',
        transfers: [_transfer('Completed', at: early)],
        withdrawals: [_withdrawal('Failed', at: late, reason: 'bank-declined')],
      );
      expect(op!.kind, OperationKind.withdrawal);
      expect(op.saga.outcome, SagaOutcome.suspended);
      expect(op.saga.reason, 'bank-declined');
    });

    test('a top-up followed on this device without a time counts as the newest', () {
      final op = pickLiveOperation(
        walletId: 'w1',
        topUps: [_topUp('Pending')],
        withdrawals: [_withdrawal('PayoutPending', at: late)],
      );
      expect(op!.kind, OperationKind.topUp);
      expect(op.saga.currentStation, 'Charging');
    });
  });

  testWidgets('SagaLine: the line is described for screen readers, and nothing moves with animations off', (
    tester,
  ) async {
    final handle = tester.ensureSemantics();
    Widget app(SagaState saga, {bool disableAnimations = false}) => MaterialApp(
      theme: transitTheme,
      home: MediaQuery(
        data: MediaQueryData(disableAnimations: disableAnimations),
        child: Scaffold(
          body: SizedBox(width: 360, child: SagaLine(saga: saga)),
        ),
      ),
    );

    await tester.pumpWidget(app(transferSaga(_transfer('Screening')), disableAnimations: true));
    expect(find.bySemanticsLabel('Transfer line, at Screening, station 3 of 4, moving'), findsOneWidget);
    // Animations off: no pulse and no travel, so nothing is scheduled.
    expect(tester.hasRunningAnimations, isFalse);

    await tester.pumpWidget(app(transferSaga(_transfer('Completed')), disableAnimations: true));
    expect(tester.hasRunningAnimations, isFalse);
    expect(find.bySemanticsLabel(RegExp('at Posted, station 4 of 4, arrived')), findsOneWidget);

    // With animations on, a change makes the train travel, and the pulse settles after a few beats.
    await tester.pumpWidget(app(transferSaga(_transfer('Screening'))));
    await tester.pumpAndSettle();
    await tester.pumpWidget(app(transferSaga(_transfer('Rejected', reason: 'amount-over-limit'))));
    expect(tester.hasRunningAnimations, isTrue);
    await tester.pumpAndSettle();
    expect(find.bySemanticsLabel(RegExp('branched to Released')), findsOneWidget);
    handle.dispose();
  });
}
