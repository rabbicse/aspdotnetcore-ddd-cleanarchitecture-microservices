import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/http/api_exception.dart';
import '../../../core/money/money.dart';
import '../../../core/ui/common_widgets.dart';
import '../application/wallet_history.dart';
import '../domain/wallet_models.dart';

/// The wallet's history lists on the wallet tab.
enum HistoryTab { activity, transfers, withdrawals }

/// The rows of one history list for a `ListView`: the items, then "Load more" while there may be more; a loading,
/// error or empty state otherwise.
List<Widget> historyRows<T>({
  required AsyncValue<HistoryPage<T>> page,
  required Widget Function(T item) tile,
  required String empty,
  required VoidCallback onRetry,
  required VoidCallback onLoadMore,
}) {
  final data = page.value;
  if (data == null) {
    return [
      if (page.hasError)
        ErrorView(error: page.error!, onRetry: onRetry)
      else
        const Padding(
          padding: EdgeInsets.symmetric(vertical: 24),
          child: Center(child: CircularProgressIndicator()),
        ),
    ];
  }
  if (data.items.isEmpty) {
    return [
      Padding(
        padding: const EdgeInsets.symmetric(vertical: 24),
        child: Text(empty, key: const Key('historyEmpty'), textAlign: TextAlign.center),
      ),
    ];
  }
  return [
    for (final item in data.items) tile(item),
    if (data.loadMoreError != null)
      Padding(
        padding: const EdgeInsets.only(top: 8),
        child: Text(describeError(data.loadMoreError!), textAlign: TextAlign.center),
      ),
    if (data.loadingMore)
      const Padding(
        padding: EdgeInsets.symmetric(vertical: 12),
        child: Center(child: CircularProgressIndicator()),
      )
    else if (data.hasMore)
      Padding(
        padding: const EdgeInsets.only(top: 8),
        child: OutlinedButton(key: const Key('loadMore'), onPressed: onLoadMore, child: const Text('Load more')),
      ),
  ];
}

/// A small coloured label for where an operation stands.
class StatusChip extends StatelessWidget {
  const StatusChip({super.key, required this.label, required this.outcome});

  final String label;
  final OperationStatus outcome;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final (background, foreground) = switch (outcome) {
      OperationStatus.inProgress => (scheme.secondaryContainer, scheme.onSecondaryContainer),
      OperationStatus.completed => (Colors.green.shade50, Colors.green.shade800),
      OperationStatus.failed => (scheme.errorContainer, scheme.onErrorContainer),
    };
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 2),
      decoration: BoxDecoration(color: background, borderRadius: BorderRadius.circular(12)),
      child: Text(
        label,
        style: Theme.of(context).textTheme.labelSmall?.copyWith(color: foreground, fontWeight: FontWeight.w600),
      ),
    );
  }
}

/// The first characters of an id, enough to tell wallets apart on screen.
String shortId(String id) => id.length <= 8 ? id : '${id.substring(0, 8)}…';

class _AmountAndStatus extends StatelessWidget {
  const _AmountAndStatus({required this.amount, this.status});

  final int amount;
  final Widget? status;

  @override
  Widget build(BuildContext context) => Column(
    mainAxisSize: MainAxisSize.min,
    crossAxisAlignment: CrossAxisAlignment.end,
    children: [
      Text(
        formatSignedTaka(amount),
        style: TextStyle(fontWeight: FontWeight.w600, color: amount > 0 ? Colors.green.shade700 : null),
      ),
      if (status != null) ...[const SizedBox(height: 4), status!],
    ],
  );
}

class LedgerTile extends StatelessWidget {
  const LedgerTile({super.key, required this.entry});

  final LedgerEntry entry;

  @override
  Widget build(BuildContext context) {
    final credit = entry.amount > 0;
    return ListTile(
      contentPadding: EdgeInsets.zero,
      leading: CircleAvatar(child: Icon(credit ? Icons.south_west : Icons.north_east, size: 18)),
      title: Text(entry.label),
      subtitle: Text(formatDateTime(entry.createdOn)),
      trailing: _AmountAndStatus(amount: entry.amount),
    );
  }
}

/// A transfer in the wallet's history: sent (`fromWalletId` is this wallet) or received.
class TransferTile extends StatelessWidget {
  const TransferTile({super.key, required this.transfer, required this.walletId, this.onTap});

  final Transfer transfer;
  final String walletId;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) {
    final sent = transfer.isSentFrom(walletId);
    final reason = transfer.rejectionReason;
    return ListTile(
      key: Key('transfer-${transfer.transferId}'),
      contentPadding: EdgeInsets.zero,
      onTap: onTap,
      leading: CircleAvatar(child: Icon(sent ? Icons.north_east : Icons.south_west, size: 18)),
      title: Text(sent ? 'Sent to ${shortId(transfer.toWalletId)}' : 'Received from ${shortId(transfer.fromWalletId)}'),
      subtitle: Text(
        [
          formatDateTime(transfer.createdOn),
          if (reason != null) 'Reason: $reason',
        ].where((s) => s.isNotEmpty).join('\n'),
      ),
      isThreeLine: reason != null,
      trailing: _AmountAndStatus(
        amount: sent ? -transfer.amount : transfer.amount,
        status: StatusChip(label: transfer.status, outcome: transfer.outcome),
      ),
    );
  }
}

class WithdrawalTile extends StatelessWidget {
  const WithdrawalTile({super.key, required this.withdrawal, this.onTap});

  final Withdrawal withdrawal;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) {
    final reason = withdrawal.failureReason;
    return ListTile(
      key: Key('withdrawal-${withdrawal.withdrawalId}'),
      contentPadding: EdgeInsets.zero,
      onTap: onTap,
      leading: const CircleAvatar(child: Icon(Icons.account_balance_outlined, size: 18)),
      title: const Text('To your bank'),
      subtitle: Text(
        [
          formatDateTime(withdrawal.createdOn),
          if (reason != null) 'Reason: $reason',
        ].where((s) => s.isNotEmpty).join('\n'),
      ),
      isThreeLine: reason != null,
      trailing: _AmountAndStatus(
        amount: -withdrawal.amount,
        status: StatusChip(
          label: withdrawal.status == 'PayoutPending' ? 'Payout pending' : withdrawal.status,
          outcome: withdrawal.outcome,
        ),
      ),
    );
  }
}

/// A top-up the device is still following (or that has just become final).
class TopUpTile extends StatelessWidget {
  const TopUpTile({super.key, required this.topUp, this.onTap, this.onCheck});

  final TopUp topUp;
  final VoidCallback? onTap;
  final VoidCallback? onCheck;

  @override
  Widget build(BuildContext context) {
    final (label, detail) = switch (topUp.outcome) {
      OperationStatus.inProgress => ('Processing', 'Waiting for the card gateway'),
      OperationStatus.completed => ('Completed', 'Added to your balance'),
      OperationStatus.failed => ('Declined', topUp.declineReason ?? 'The card was declined'),
    };
    return ListTile(
      key: Key('topUp-${topUp.topUpId}'),
      contentPadding: EdgeInsets.zero,
      onTap: onTap,
      leading: const CircleAvatar(child: Icon(Icons.add_card, size: 18)),
      title: Text('Top-up ${formatTaka(topUp.amount)}'),
      subtitle: Text(detail),
      trailing: Row(
        mainAxisSize: MainAxisSize.min,
        children: [
          StatusChip(label: label, outcome: topUp.outcome),
          if (onCheck != null && !topUp.outcome.isFinal)
            IconButton(
              key: Key('checkTopUp-${topUp.topUpId}'),
              tooltip: 'Check again',
              icon: const Icon(Icons.refresh),
              onPressed: onCheck,
            ),
        ],
      ),
    );
  }
}
