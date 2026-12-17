import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/money/money.dart';
import '../../../core/ui/common_widgets.dart';
import '../application/wallet_providers.dart';
import '../domain/wallet_models.dart';

/// Follows a transfer or withdrawal saga until it completes or fails.
class OperationStatusScreen extends ConsumerWidget {
  const OperationStatusScreen.transfer({super.key, required String transferId}) : _id = transferId, _isTransfer = true;

  const OperationStatusScreen.withdrawal({super.key, required String withdrawalId})
    : _id = withdrawalId,
      _isTransfer = false;

  final String _id;
  final bool _isTransfer;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final AsyncValue<_Operation> operation = _isTransfer
        ? ref.watch(transferStatusProvider(_id)).whenData(_Operation.fromTransfer)
        : ref.watch(withdrawalStatusProvider(_id)).whenData(_Operation.fromWithdrawal);
    final title = _isTransfer ? 'Transfer' : 'Withdrawal';

    return Scaffold(
      appBar: AppBar(title: Text(title)),
      body: switch (operation.value) {
        final op? => _OperationView(operation: op),
        null when operation.hasError => ErrorView(
          error: operation.error!,
          onRetry: () =>
              _isTransfer ? ref.invalidate(transferStatusProvider(_id)) : ref.invalidate(withdrawalStatusProvider(_id)),
        ),
        null => const Center(child: CircularProgressIndicator()),
      },
    );
  }
}

/// What the screen shows, the same for both sagas.
class _Operation {
  const _Operation({
    required this.amount,
    required this.outcome,
    required this.headline,
    required this.explanation,
    this.updatedOn,
  });

  factory _Operation.fromTransfer(Transfer t) => _Operation(
    amount: t.amount,
    outcome: t.outcome,
    updatedOn: t.updatedOn,
    headline: switch (t.outcome) {
      OperationStatus.inProgress => 'Checking your transfer',
      OperationStatus.completed => 'Money sent',
      OperationStatus.failed => 'Transfer rejected',
    },
    explanation: switch (t.outcome) {
      OperationStatus.inProgress => 'Every transfer is screened before it is posted. The money is on hold meanwhile.',
      OperationStatus.completed => 'The recipient has the money.',
      OperationStatus.failed =>
        '${t.rejectionReason ?? 'The transfer did not pass screening.'} '
            'The money on hold is available again.',
    },
  );

  factory _Operation.fromWithdrawal(Withdrawal w) => _Operation(
    amount: w.amount,
    outcome: w.outcome,
    updatedOn: w.updatedOn,
    headline: switch (w.outcome) {
      OperationStatus.inProgress => 'Paying out to your bank',
      OperationStatus.completed => 'Withdrawal complete',
      OperationStatus.failed => 'Withdrawal failed',
    },
    explanation: switch (w.outcome) {
      OperationStatus.inProgress => 'The bank is processing it. The money is on hold meanwhile.',
      OperationStatus.completed => 'The money is on its way to your bank account.',
      OperationStatus.failed =>
        '${w.failureReason ?? 'The bank could not pay out.'} '
            'The money on hold is available again.',
    },
  );

  final int amount;
  final OperationStatus outcome;
  final String headline;
  final String explanation;
  final DateTime? updatedOn;
}

class _OperationView extends StatelessWidget {
  const _OperationView({required this.operation});

  final _Operation operation;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final (icon, color) = switch (operation.outcome) {
      OperationStatus.inProgress => (Icons.hourglass_top, theme.colorScheme.primary),
      OperationStatus.completed => (Icons.check_circle, Colors.green.shade700),
      OperationStatus.failed => (Icons.cancel, theme.colorScheme.error),
    };
    return ListView(
      padding: const EdgeInsets.all(24),
      children: [
        Icon(icon, size: 64, color: color),
        const SizedBox(height: 16),
        Text(operation.headline, textAlign: TextAlign.center, style: theme.textTheme.headlineSmall),
        const SizedBox(height: 8),
        Text(formatTaka(operation.amount), textAlign: TextAlign.center, style: theme.textTheme.headlineMedium),
        const SizedBox(height: 16),
        Text(operation.explanation, textAlign: TextAlign.center),
        if (operation.outcome == OperationStatus.inProgress) ...[
          const SizedBox(height: 24),
          const LinearProgressIndicator(),
        ],
        if (operation.updatedOn != null) ...[
          const SizedBox(height: 16),
          Text(
            'Updated ${formatDateTime(operation.updatedOn)}',
            textAlign: TextAlign.center,
            style: theme.textTheme.bodySmall,
          ),
        ],
        if (operation.outcome.isFinal) ...[
          const SizedBox(height: 32),
          FilledButton(onPressed: () => Navigator.of(context).maybePop(), child: const Text('Done')),
        ],
      ],
    );
  }
}
