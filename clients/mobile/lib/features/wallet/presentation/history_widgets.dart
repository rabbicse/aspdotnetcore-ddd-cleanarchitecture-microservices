import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/http/api_exception.dart';
import '../../../core/money/money.dart';
import '../../../core/saga/saga.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/saga_line.dart';
import '../../../core/ui/theme.dart';
import '../application/wallet_history.dart';
import '../domain/wallet_models.dart';
import '../domain/wallet_sagas.dart';

/// The wallet's history lists on the wallet tab.
enum HistoryTab { activity, transfers, withdrawals }

/// The rows of one history list for a `ListView`, as a departures board: the items, then "Load more" while there may
/// be more; a loading, error or empty state otherwise.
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
        padding: const EdgeInsets.symmetric(vertical: 28, horizontal: 8),
        child: Text(
          empty,
          key: const Key('historyEmpty'),
          textAlign: TextAlign.center,
          style: const TextStyle(color: TransitColors.muted),
        ),
      ),
    ];
  }
  return [
    for (var i = 0; i < data.items.length; i++) ...[if (i > 0) const Divider(), tile(data.items[i])],
    if (data.loadMoreError != null)
      Padding(padding: const EdgeInsets.only(top: 8), child: FormError(describeError(data.loadMoreError!))),
    if (data.loadingMore)
      const Padding(
        padding: EdgeInsets.symmetric(vertical: 12),
        child: Center(child: CircularProgressIndicator()),
      )
    else if (data.hasMore)
      Padding(
        padding: const EdgeInsets.only(top: 12),
        child: OutlinedButton(key: const Key('loadMore'), onPressed: onLoadMore, child: const Text('Load more')),
      ),
  ];
}

/// Where an operation stands, as text in an outlined badge: never by colour alone.
class StatusChip extends StatelessWidget {
  const StatusChip({super.key, required this.label, required this.outcome});

  final String label;
  final OperationStatus outcome;

  @override
  Widget build(BuildContext context) {
    final (border, text) = switch (outcome) {
      OperationStatus.inProgress => (TransitColors.control, TransitColors.porcelain),
      OperationStatus.completed => (TransitColors.porcelain, TransitColors.porcelain),
      OperationStatus.failed => (TransitColors.scarlet, TransitColors.scarletText),
    };
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 7, vertical: 3),
      decoration: BoxDecoration(
        border: Border.all(color: border, width: outcome == OperationStatus.inProgress ? 1 : 1.25),
        borderRadius: BorderRadius.circular(4),
      ),
      child: Text(label, style: TransitText.station.copyWith(color: text, letterSpacing: 0.4, fontSize: 11.5)),
    );
  }
}

/// The last six characters: time-ordered ids share their prefix, so the tail tells them apart.
String shortId(String id) => id.length <= 6 ? id : '…${id.substring(id.length - 6)}';

/// The line a ledger entry belongs to, from its kind (`TopUp`, `TransferIn`, `TransferOut`, `Withdrawal`, ...).
TransitLine? lineOfLedgerKind(String kind) {
  final k = kind.toLowerCase();
  if (k.contains('topup')) return TransitLine.moneyIn;
  if (k.contains('transfer')) {
    return k.contains('in') && !k.contains('out') ? TransitLine.moneyIn : TransitLine.transfer;
  }
  if (k.contains('withdraw') || k.contains('payout')) return TransitLine.withdrawal;
  return null;
}

/// A departures-board row: line chip, what and where, the compact line, and amount and status on the right.
class BoardRow extends StatelessWidget {
  const BoardRow({
    super.key,
    required this.line,
    required this.title,
    required this.amount,
    this.details = const [],
    this.saga,
    this.status,
    this.onTap,
  });

  final TransitLine? line;
  final String title;
  final int amount;
  final List<String> details;
  final SagaState? saga;
  final Widget? status;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final l = line;
    return InkWell(
      onTap: onTap,
      borderRadius: BorderRadius.circular(6),
      child: ConstrainedBox(
        constraints: const BoxConstraints(minHeight: 56),
        child: Padding(
          padding: const EdgeInsets.symmetric(vertical: 12, horizontal: 4),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Padding(
                padding: const EdgeInsets.only(top: 7),
                child: Container(
                  width: 18,
                  height: 5,
                  decoration: BoxDecoration(
                    color: l == null ? null : TransitColors.ink(l),
                    border: l == null ? Border.all(color: TransitColors.faint) : null,
                    borderRadius: BorderRadius.circular(3),
                  ),
                ),
              ),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(title, style: theme.textTheme.titleMedium),
                    if (saga != null) ...[
                      const SizedBox(height: 8),
                      Padding(
                        padding: const EdgeInsets.only(right: 12),
                        child: SagaLine(saga: saga!, compact: true),
                      ),
                    ],
                    if (details.isNotEmpty) ...[
                      const SizedBox(height: 6),
                      Text(details.join('\n'), style: theme.textTheme.bodySmall),
                    ],
                  ],
                ),
              ),
              const SizedBox(width: 8),
              Column(
                crossAxisAlignment: CrossAxisAlignment.end,
                children: [
                  Text(
                    formatSignedTaka(amount),
                    style: TransitText.money.copyWith(color: amount > 0 ? TransitColors.green : null),
                  ),
                  if (status != null) ...[const SizedBox(height: 6), status!],
                ],
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class LedgerTile extends StatelessWidget {
  const LedgerTile({super.key, required this.entry});

  final LedgerEntry entry;

  @override
  Widget build(BuildContext context) => BoardRow(
    line: lineOfLedgerKind(entry.kind),
    title: entry.label,
    amount: entry.amount,
    details: [formatDateTime(entry.createdOn)].where((s) => s.isNotEmpty).toList(),
  );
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
    final saga = transferSaga(transfer, walletId: walletId);
    return BoardRow(
      key: Key('transfer-${transfer.transferId}'),
      onTap: onTap,
      line: saga.line,
      title: sent ? 'Sent to ${shortId(transfer.toWalletId)}' : 'Received from ${shortId(transfer.fromWalletId)}',
      saga: saga,
      details: [
        formatDateTime(transfer.createdOn),
        if (reason != null) 'Reason: $reason',
      ].where((s) => s.isNotEmpty).toList(),
      amount: sent ? -transfer.amount : transfer.amount,
      status: StatusChip(label: transfer.status, outcome: transfer.outcome),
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
    return BoardRow(
      key: Key('withdrawal-${withdrawal.withdrawalId}'),
      onTap: onTap,
      line: TransitLine.withdrawal,
      title: 'To your bank',
      saga: withdrawalSaga(withdrawal),
      details: [
        formatDateTime(withdrawal.createdOn),
        if (reason != null) 'Reason: $reason',
      ].where((s) => s.isNotEmpty).toList(),
      amount: -withdrawal.amount,
      status: StatusChip(
        label: withdrawal.status == 'PayoutPending' ? 'Payout pending' : withdrawal.status,
        outcome: withdrawal.outcome,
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
    final theme = Theme.of(context);
    final (label, detail) = switch (topUp.outcome) {
      OperationStatus.inProgress => ('Processing', 'Waiting for the card gateway'),
      OperationStatus.completed => ('Completed', 'Added to your balance'),
      OperationStatus.failed => ('Declined', topUp.declineReason ?? 'The card was declined'),
    };
    return InkWell(
      key: Key('topUp-${topUp.topUpId}'),
      onTap: onTap,
      borderRadius: BorderRadius.circular(6),
      child: Padding(
        padding: const EdgeInsets.symmetric(vertical: 8, horizontal: 4),
        child: Row(
          children: [
            Container(
              width: 18,
              height: 5,
              decoration: BoxDecoration(color: TransitColors.green, borderRadius: BorderRadius.circular(3)),
            ),
            const SizedBox(width: 12),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text('Top-up ${formatTaka(topUp.amount)}', style: theme.textTheme.titleMedium),
                  const SizedBox(height: 2),
                  Text(detail, style: theme.textTheme.bodySmall),
                ],
              ),
            ),
            StatusChip(label: label, outcome: topUp.outcome),
            if (onCheck != null && !topUp.outcome.isFinal)
              IconButton(
                key: Key('checkTopUp-${topUp.topUpId}'),
                tooltip: 'Check again',
                icon: const Icon(Icons.refresh),
                onPressed: onCheck,
              )
            else
              const SizedBox(width: 8),
          ],
        ),
      ),
    );
  }
}
