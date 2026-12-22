import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/developer_panel.dart';
import '../../../core/money/money.dart';
import '../../../core/saga/saga.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/money_widgets.dart';
import '../../../core/ui/saga_line.dart';
import '../../../core/ui/shell.dart';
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

    return WalletScaffold(
      appBar: const WalletAppBar(actions: [DeveloperButton()]),
      body: switch (operation.value) {
        final op? => _OperationView(operation: op, id: _id, title: title),
        null when operation.hasError => ReadableWidth(
          child: ErrorView(
            error: operation.error!,
            onRetry: () => switch (_kind) {
              _Kind.topUp => ref.invalidate(topUpStatusProvider(_id)),
              _Kind.transfer => ref.invalidate(transferStatusProvider(_id)),
              _Kind.withdrawal => ref.invalidate(withdrawalStatusProvider(_id)),
            },
          ),
        ),
        null => const Center(child: CircularProgressIndicator()),
      },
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

/// The arrival board: a card in the money's colour (the alert colours when it stopped) with the board status, the
/// headline and the amount on its top, then the full saga line, the service alert with the reason code, the outcome
/// in words and the operation's id.
class _OperationView extends StatelessWidget {
  const _OperationView({required this.operation, required this.id, required this.title});

  final _Operation operation;
  final String id;
  final String title;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final colors = context.colors;
    final saga = operation.saga;
    final suspended = saga.outcome == SagaOutcome.suspended;
    final (boardStatus, tone) = switch (saga.outcome) {
      SagaOutcome.moving => ('En route', PillTone.waiting),
      SagaOutcome.arrived => ('Arrived', PillTone.done),
      SagaOutcome.suspended => ('Suspended', PillTone.alert),
    };
    final ink = suspended ? colors.alertText : colors.tile(saga.line).ink;
    return BandedScroll(
      maxWidth: 640,
      header: BandHeading(title),
      children: [
        const SizedBox(height: 16),
        Semantics(
          container: true,
          liveRegion: true,
          child: MoneyCard(
            line: saga.line,
            alert: suspended,
            top: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                StatusPill(boardStatus, tone: tone),
                const SizedBox(height: 10),
                Semantics(
                  header: true,
                  child: Text(operation.headline, style: theme.textTheme.headlineSmall?.copyWith(color: ink)),
                ),
                const SizedBox(height: 2),
                FittedBox(
                  fit: BoxFit.scaleDown,
                  alignment: Alignment.centerLeft,
                  child: Text(
                    formatTaka(operation.amount),
                    maxLines: 1,
                    style: theme.textTheme.displaySmall?.copyWith(color: ink),
                  ),
                ),
              ],
            ),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                SagaLine(saga: saga),
                if (suspended) ...[
                  const SizedBox(height: 22),
                  ServiceAlert(
                    title: operation.alertTitle,
                    children: [
                      Text(operation.alert ?? '', style: WalletText.mono.copyWith(color: colors.fg, fontSize: 14)),
                    ],
                  ),
                ],
                const SizedBox(height: 18),
                Text(operation.explanation, style: theme.textTheme.bodyLarge),
                const SizedBox(height: 16),
                const Divider(),
                const SizedBox(height: 12),
                LabelledValue(label: 'Id', value: id, mono: true),
                if (operation.updatedOn != null) ...[
                  const SizedBox(height: 10),
                  LabelledValue(
                    label: 'Updated',
                    value: formatDateTime(operation.updatedOn),
                    style: theme.textTheme.bodyMedium,
                  ),
                ],
              ],
            ),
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
