import '../../../core/saga/saga.dart';
import 'wallet_models.dart';

/// The wallet's three sagas as lines, mapped only from the states the Wallet API reports.
///
/// Top-up: Requested → Charging → Credited | Declined (`Pending` → `Completed` | `Declined`).
/// Transfer: Requested → Held → Screening → Posted | Rejected → Released (`Screening` → `Completed` | `Rejected`).
/// Withdrawal: Requested → Held → Paying out → Paid | Failed → Released (`PayoutPending` → `Completed` | `Failed`).
const topUpStations = ['Requested', 'Charging', 'Credited'];
const transferStations = ['Requested', 'Held', 'Screening', 'Posted'];
const withdrawalStations = ['Requested', 'Held', 'Paying out', 'Paid'];

/// The station a hold is given back at when a transfer or withdrawal fails.
const releasedStation = 'Released';

SagaState topUpSaga(TopUp topUp) => switch (topUp.outcome) {
  OperationStatus.inProgress => const SagaState(
    line: TransitLine.moneyIn,
    stations: topUpStations,
    current: 1,
    outcome: SagaOutcome.moving,
  ),
  OperationStatus.completed => const SagaState(
    line: TransitLine.moneyIn,
    stations: topUpStations,
    current: 2,
    outcome: SagaOutcome.arrived,
  ),
  OperationStatus.failed => SagaState(
    line: TransitLine.moneyIn,
    stations: const ['Requested', 'Charging', 'Declined'],
    current: 2,
    outcome: SagaOutcome.suspended,
    reason: topUp.declineReason,
    terminus: topUpStations.last,
  ),
};

/// A transfer seen from [walletId]: sent ones ride the transfer line, received ones the money-in line. Without a
/// wallet (the status screen follows the sender's own transfer) it is the transfer line.
SagaState transferSaga(Transfer transfer, {String? walletId}) {
  final line = walletId != null && !transfer.isSentFrom(walletId) ? TransitLine.moneyIn : TransitLine.transfer;
  return switch (transfer.outcome) {
    OperationStatus.inProgress => SagaState(
      line: line,
      stations: transferStations,
      current: 2,
      outcome: SagaOutcome.moving,
    ),
    OperationStatus.completed => SagaState(
      line: line,
      stations: transferStations,
      current: 3,
      outcome: SagaOutcome.arrived,
    ),
    OperationStatus.failed => SagaState(
      line: line,
      stations: const ['Requested', 'Held', 'Screening', 'Rejected'],
      current: 3,
      outcome: SagaOutcome.suspended,
      branch: releasedStation,
      reason: transfer.rejectionReason,
      terminus: transferStations.last,
    ),
  };
}

SagaState withdrawalSaga(Withdrawal withdrawal) => switch (withdrawal.outcome) {
  OperationStatus.inProgress => const SagaState(
    line: TransitLine.withdrawal,
    stations: withdrawalStations,
    current: 2,
    outcome: SagaOutcome.moving,
  ),
  OperationStatus.completed => const SagaState(
    line: TransitLine.withdrawal,
    stations: withdrawalStations,
    current: 3,
    outcome: SagaOutcome.arrived,
  ),
  OperationStatus.failed => SagaState(
    line: TransitLine.withdrawal,
    stations: const ['Requested', 'Held', 'Paying out', 'Failed'],
    current: 3,
    outcome: SagaOutcome.suspended,
    branch: releasedStation,
    reason: withdrawal.failureReason,
    terminus: withdrawalStations.last,
  ),
};

/// The routes shown on the forms before anything is sent.
const plannedTopUp = SagaState.planned(line: TransitLine.moneyIn, stations: topUpStations);
const plannedTransfer = SagaState.planned(line: TransitLine.transfer, stations: transferStations);
const plannedWithdrawal = SagaState.planned(line: TransitLine.withdrawal, stations: withdrawalStations);
