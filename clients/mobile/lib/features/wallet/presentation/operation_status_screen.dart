import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/developer_panel.dart';
import '../../../core/money/money.dart';
import '../../../core/saga/saga.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/saga_line.dart';
import '../../../core/ui/theme.dart';
import '../application/wallet_providers.dart';
import '../domain/wallet_models.dart';
import '../domain/wallet_sagas.dart';

enum _Kind { topUp, transfer, withdrawal }

/// Follows a top-up, transfer or withdrawal until it completes or fails: one arrival board, the whole screen.
class OperationStatusScreen extends ConsumerWidget {
  /// A top-up the card gateway has not answered yet (e.g. after the top-up screen stopped waiting).
  const OperationStatusScreen.topUp({super.key, required String topUpId}) : _id = topUpId, _kind = _Kind.topUp;

  const OperationStatusScreen.transfer({super.key, required String transferId})
    : _id = transferId,
      _kind = _Kind.transfer;

  const OperationStatusScreen.withdrawal({super.key, required String withdrawalId})
    : _id = withdrawalId,
      _kind = _Kind.withdrawal;

  final String _id;
  final _Kind _kind;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final AsyncValue<_Operation> operation = switch (_kind) {
      _Kind.topUp => ref.watch(topUpStatusProvider(_id)).whenData(_Operation.fromTopUp),
      _Kind.transfer => ref.watch(transferStatusProvider(_id)).whenData(_Operation.fromTransfer),
      _Kind.withdrawal => ref.watch(withdrawalStatusProvider(_id)).whenData(_Operation.fromWithdrawal),
    };
    final title = switch (_kind) {
      _Kind.topUp => 'Top-up',
      _Kind.transfer => 'Transfer',
      _Kind.withdrawal => 'Withdrawal',
    };

    return Scaffold(
      appBar: AppBar(title: Text(title), actions: const [DeveloperButton(), SizedBox(width: 4)]),
      body: ContentWidth(
        child: switch (operation.value) {
          final op? => _OperationView(operation: op, id: _id),
          null when operation.hasError => ErrorView(
            error: operation.error!,
            onRetry: () => switch (_kind) {
              _Kind.topUp => ref.invalidate(topUpStatusProvider(_id)),
              _Kind.transfer => ref.invalidate(transferStatusProvider(_id)),
              _Kind.withdrawal => ref.invalidate(withdrawalStatusProvider(_id)),
            },
          ),
          null => const Center(child: CircularProgressIndicator()),
        },
      ),
    );
  }
}

/// What the screen shows, the same for every operation.
class _Operation {
  const _Operation({
    required this.amount,
    required this.saga,
    required this.headline,
    required this.explanation,
    required this.alertTitle,
    this.alert,
    this.updatedOn,
  });

  factory _Operation.fromTopUp(TopUp t) => _Operation(
    amount: t.amount,
    saga: topUpSaga(t),
    updatedOn: t.updatedOn,
    headline: switch (t.outcome) {
      OperationStatus.inProgress => 'Waiting for the card',
      OperationStatus.completed => 'Topped up',
      OperationStatus.failed => 'Card declined',
    },
    explanation: switch (t.outcome) {
      OperationStatus.inProgress =>
        'The card gateway has not answered yet. The balance updates once it does; you can leave this screen.',
      OperationStatus.completed => 'The money is in your wallet.',
      OperationStatus.failed => 'Nothing was added to your wallet.',
    },
    alertTitle: 'Declined by the card gateway',
    alert: t.declineReason ?? 'The card was declined.',
  );

  factory _Operation.fromTransfer(Transfer t) => _Operation(
    amount: t.amount,
    saga: transferSaga(t),
    updatedOn: t.updatedOn,
    headline: switch (t.outcome) {
      OperationStatus.inProgress => 'Checking your transfer',
      OperationStatus.completed => 'Money sent',
      OperationStatus.failed => 'Transfer rejected',
    },
    explanation: switch (t.outcome) {
      OperationStatus.inProgress => 'Every transfer is screened before it is posted. The money is on hold meanwhile.',
      OperationStatus.completed => 'The recipient has the money.',
      OperationStatus.failed => 'The money on hold is available again.',
    },
    alertTitle: 'Rejected by screening',
    alert: t.rejectionReason ?? 'The transfer did not pass screening.',
  );

  factory _Operation.fromWithdrawal(Withdrawal w) => _Operation(
    amount: w.amount,
    saga: withdrawalSaga(w),
    updatedOn: w.updatedOn,
    headline: switch (w.outcome) {
      OperationStatus.inProgress => 'Paying out to your bank',
      OperationStatus.completed => 'Withdrawal complete',
      OperationStatus.failed => 'Withdrawal failed',
    },
    explanation: switch (w.outcome) {
      OperationStatus.inProgress => 'The bank is processing it. The money is on hold meanwhile.',
      OperationStatus.completed => 'The money is on its way to your bank account.',
      OperationStatus.failed => 'The money on hold is available again.',
    },
    alertTitle: 'The payout failed',
    alert: w.failureReason ?? 'The bank could not pay out.',
  );

  final int amount;
  final SagaState saga;
  final String headline;
  final String explanation;
  final String alertTitle;

  /// The reason, shown only when the saga is suspended.
  final String? alert;
  final DateTime? updatedOn;
}

/// The arrival board: the line, the board status (en route, arrived, suspended), the headline and amount, the full
/// saga line, the service alert with the reason code, and the outcome in words.
class _OperationView extends StatelessWidget {
  const _OperationView({required this.operation, required this.id});

  final _Operation operation;
  final String id;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final saga = operation.saga;
    final suspended = saga.outcome == SagaOutcome.suspended;
    final (boardStatus, boardColor) = switch (saga.outcome) {
      SagaOutcome.moving => ('En route', TransitColors.porcelain),
      SagaOutcome.arrived => ('Arrived', TransitColors.porcelain),
      SagaOutcome.suspended => ('Suspended', TransitColors.scarletText),
    };
    return ListView(
      padding: const EdgeInsets.fromLTRB(16, 20, 16, 32),
      children: [
        Panel(
          outline: suspended ? TransitColors.scarlet : TransitColors.control,
          padding: const EdgeInsets.fromLTRB(20, 18, 20, 22),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Row(
                children: [
                  // The app bar and the headline already name the operation: the chip is the line's ink only.
                  LineChip(line: saga.line, showLabel: false),
                  const Spacer(),
                  Semantics(
                    liveRegion: true,
                    label: boardStatus,
                    child: ExcludeSemantics(
                      child: Text(
                        stationCase(boardStatus),
                        style: TransitText.station.copyWith(color: boardColor, fontSize: 13, letterSpacing: 2),
                      ),
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 10),
              const Divider(),
              const SizedBox(height: 18),
              Semantics(header: true, child: Text(operation.headline, style: theme.textTheme.headlineSmall)),
              const SizedBox(height: 6),
              Text(formatTaka(operation.amount), style: theme.textTheme.displayMedium),
              const SizedBox(height: 26),
              SagaLine(saga: saga),
              if (suspended) ...[
                const SizedBox(height: 22),
                ServiceAlert(
                  title: operation.alertTitle,
                  children: [
                    Text(
                      operation.alert ?? '',
                      style: TransitText.mono.copyWith(color: TransitColors.porcelain, fontSize: 14),
                    ),
                  ],
                ),
              ],
              const SizedBox(height: 18),
              Text(operation.explanation, style: theme.textTheme.bodyLarge),
              const SizedBox(height: 18),
              const Divider(),
              const SizedBox(height: 12),
              _Meta(label: 'Id', value: id, mono: true),
              if (operation.updatedOn != null) _Meta(label: 'Updated', value: formatDateTime(operation.updatedOn)),
            ],
          ),
        ),
        if (saga.isFinal) ...[
          const SizedBox(height: 24),
          FilledButton(onPressed: () => Navigator.of(context).maybePop(), child: const Text('Done')),
        ] else ...[
          const SizedBox(height: 16),
          Text(
            'Updates arrive live; you can leave this screen.',
            textAlign: TextAlign.center,
            style: theme.textTheme.bodySmall,
          ),
        ],
      ],
    );
  }
}

class _Meta extends StatelessWidget {
  const _Meta({required this.label, required this.value, this.mono = false});

  final String label;
  final String value;
  final bool mono;

  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.only(top: 4),
    child: Row(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        SizedBox(width: 72, child: Text(stationCase(label), style: TransitText.station)),
        Expanded(
          child: SelectableText(
            value,
            style: mono
                ? TransitText.mono
                : Theme.of(context).textTheme.bodySmall?.copyWith(color: TransitColors.muted),
          ),
        ),
      ],
    ),
  );
}
