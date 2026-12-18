import '../../../core/saga/saga.dart';
import 'wallet_models.dart';
import 'wallet_sagas.dart';

enum OperationKind { topUp, transfer, withdrawal }

/// The operation the wallet's live line shows.
class LiveOperation {
  const LiveOperation({
    required this.kind,
    required this.id,
    required this.saga,
    required this.amount,
    required this.label,
    this.at,
  });

  final OperationKind kind;
  final String id;
  final SagaState saga;

  /// Unsigned minor units.
  final int amount;

  /// What it is, e.g. `Top-up`, `Transfer to 1a2b3c4d…`, `Received`, `Withdrawal`.
  final String label;
  final DateTime? at;

  bool get inFlight => !saga.isFinal;
}

/// Picks what the live line shows: the newest operation still in flight; when none is, the newest that ended (so the
/// line shows its terminus); `null` when there is nothing yet. Only data the app already has: the top-ups followed
/// on this device and the first page of transfers and withdrawals. A followed top-up without a time counts as the
/// newest (it was made on this device a moment ago).
LiveOperation? pickLiveOperation({
  required String walletId,
  List<TopUp> topUps = const [],
  List<Transfer> transfers = const [],
  List<Withdrawal> withdrawals = const [],
}) {
  final all = <LiveOperation>[
    for (final t in topUps)
      LiveOperation(
        kind: OperationKind.topUp,
        id: t.topUpId,
        saga: topUpSaga(t),
        amount: t.amount,
        label: 'Top-up',
        at: t.updatedOn,
      ),
    for (final t in transfers)
      LiveOperation(
        kind: OperationKind.transfer,
        id: t.transferId,
        saga: transferSaga(t, walletId: walletId),
        amount: t.amount,
        label: t.isSentFrom(walletId) ? 'Transfer' : 'Received',
        at: t.createdOn ?? t.updatedOn,
      ),
    for (final w in withdrawals)
      LiveOperation(
        kind: OperationKind.withdrawal,
        id: w.withdrawalId,
        saga: withdrawalSaga(w),
        amount: w.amount,
        label: 'Withdrawal',
        at: w.createdOn ?? w.updatedOn,
      ),
  ];
  if (all.isEmpty) return null;
  final far = DateTime.utc(9999);
  int newestFirst(LiveOperation a, LiveOperation b) => (b.at ?? far).compareTo(a.at ?? far);
  final moving = all.where((op) => op.inFlight).toList()..sort(newestFirst);
  if (moving.isNotEmpty) return moving.first;
  return (all..sort(newestFirst)).first;
}
