import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/money/money.dart';
import '../../../core/ui/common_widgets.dart';
import '../../realtime/application/realtime_providers.dart';
import '../application/wallet_history.dart';
import '../application/wallet_providers.dart';
import '../domain/wallet_models.dart';
import 'history_widgets.dart';
import 'operation_status_screen.dart';
import 'top_up_screen.dart';
import 'transfer_screen.dart';
import 'withdraw_screen.dart';

/// The verified customer's wallet: waits for it to open, then shows balance, actions and history.
class WalletView extends ConsumerWidget {
  const WalletView({super.key, required this.customerId});

  final String customerId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final lookup = ref.watch(walletLookupProvider(customerId));
    if (lookup.value case final wallet?) return WalletOverviewView(walletId: wallet.walletId);
    if (lookup.hasError && !lookup.hasValue) {
      return ErrorView(error: lookup.error!, onRetry: () => ref.invalidate(walletLookupProvider(customerId)));
    }
    return ListView(
      padding: const EdgeInsets.all(16),
      children: const [
        WaitingView(
          icon: Icons.account_balance_wallet_outlined,
          title: 'You are verified',
          message: 'Opening your wallet. This takes a moment.',
        ),
      ],
    );
  }
}

/// Balance, actions, top-ups still being followed, and the history (activity, transfers, withdrawals).
class WalletOverviewView extends ConsumerStatefulWidget {
  const WalletOverviewView({super.key, required this.walletId});

  final String walletId;

  @override
  ConsumerState<WalletOverviewView> createState() => _WalletOverviewViewState();
}

class _WalletOverviewViewState extends ConsumerState<WalletOverviewView> {
  var _tab = HistoryTab.activity;

  String get _id => widget.walletId;

  Future<void> _reloadHistory() => switch (_tab) {
    HistoryTab.activity => ref.read(ledgerHistoryProvider(_id).notifier).reload(),
    HistoryTab.transfers => ref.read(transferHistoryProvider(_id).notifier).reload(),
    HistoryTab.withdrawals => ref.read(withdrawalHistoryProvider(_id).notifier).reload(),
  };

  /// Re-reads everything the tab shows (after moving money, on a live push, on pull-to-refresh).
  Future<void> _reread() async {
    ref
      ..invalidate(walletProvider(_id))
      ..invalidate(pendingTopUpsProvider(_id));
    await _reloadHistory();
  }

  Future<void> _refresh() async {
    try {
      await Future.wait([
        ref.refresh(walletProvider(_id).future),
        ref.refresh(pendingTopUpsProvider(_id).future),
        _reloadHistory(),
      ]);
    } on Object {
      // Shown by the views that failed.
    }
  }

  Future<void> _open(Widget screen) async {
    await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => screen));
    await _reread();
  }

  @override
  Widget build(BuildContext context) {
    final walletValue = ref.watch(walletProvider(_id));
    // Live updates: re-read on each push about this wallet (and after each reconnect).
    ref.listen(walletPushesProvider(_id), (_, next) {
      if (next.hasValue) unawaited(_reread());
    });
    // A followed top-up that has just become final changed the balance and the ledger.
    ref.listen(pendingTopUpsProvider(_id), (_, next) {
      if (next.value?.any((topUp) => topUp.outcome.isFinal) ?? false) {
        ref.invalidate(walletProvider(_id));
        unawaited(ref.read(ledgerHistoryProvider(_id).notifier).reload());
      }
    });

    final wallet = walletValue.value;
    if (wallet == null) {
      return walletValue.hasError
          ? ErrorView(error: walletValue.error!, onRetry: () => ref.invalidate(walletProvider(_id)))
          : const Center(child: CircularProgressIndicator());
    }
    final topUps = ref.watch(pendingTopUpsProvider(_id)).value ?? const <TopUp>[];
    return RefreshIndicator(
      onRefresh: _refresh,
      child: ListView(
        // Pull-to-refresh works even when the content is shorter than the screen.
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.all(16),
        children: [
          _BalanceCard(wallet: wallet),
          const SizedBox(height: 16),
          Row(
            children: [
              Expanded(
                child: _ActionButton(
                  icon: Icons.add_card,
                  label: 'Top up',
                  onPressed: () => _open(TopUpScreen(walletId: _id)),
                ),
              ),
              const SizedBox(width: 8),
              Expanded(
                child: _ActionButton(
                  icon: Icons.send_outlined,
                  label: 'Send',
                  onPressed: () => _open(TransferScreen(fromWallet: wallet)),
                ),
              ),
              const SizedBox(width: 8),
              Expanded(
                child: _ActionButton(
                  icon: Icons.account_balance_outlined,
                  label: 'Withdraw',
                  onPressed: () => _open(WithdrawScreen(wallet: wallet)),
                ),
              ),
            ],
          ),
          if (topUps.isNotEmpty) ...[
            const SizedBox(height: 24),
            Text('Top-ups', style: Theme.of(context).textTheme.titleMedium),
            for (final topUp in topUps)
              TopUpTile(
                topUp: topUp,
                onTap: topUp.outcome.isFinal ? null : () => _open(OperationStatusScreen.topUp(topUpId: topUp.topUpId)),
                onCheck: () => ref.invalidate(pendingTopUpsProvider(_id)),
              ),
          ],
          const SizedBox(height: 24),
          Text('History', style: Theme.of(context).textTheme.titleMedium),
          const SizedBox(height: 8),
          SegmentedButton<HistoryTab>(
            key: const Key('historyTabs'),
            showSelectedIcon: false,
            segments: const [
              ButtonSegment(value: HistoryTab.activity, label: Text('Activity')),
              ButtonSegment(value: HistoryTab.transfers, label: Text('Transfers')),
              ButtonSegment(value: HistoryTab.withdrawals, label: Text('Withdrawals')),
            ],
            selected: {_tab},
            onSelectionChanged: (selection) => setState(() => _tab = selection.first),
          ),
          const SizedBox(height: 8),
          ...switch (_tab) {
            HistoryTab.activity => historyRows(
              page: ref.watch(ledgerHistoryProvider(_id)),
              tile: (entry) => LedgerTile(entry: entry),
              empty: 'No activity yet. Top up to get started.',
              onRetry: () => ref.invalidate(ledgerHistoryProvider(_id)),
              onLoadMore: () => ref.read(ledgerHistoryProvider(_id).notifier).loadMore(),
            ),
            HistoryTab.transfers => historyRows(
              page: ref.watch(transferHistoryProvider(_id)),
              tile: (transfer) => TransferTile(
                transfer: transfer,
                walletId: _id,
                onTap: transfer.outcome.isFinal
                    ? null
                    : () => _open(OperationStatusScreen.transfer(transferId: transfer.transferId)),
              ),
              empty: 'No transfers yet. Money you send or receive shows here.',
              onRetry: () => ref.invalidate(transferHistoryProvider(_id)),
              onLoadMore: () => ref.read(transferHistoryProvider(_id).notifier).loadMore(),
            ),
            HistoryTab.withdrawals => historyRows(
              page: ref.watch(withdrawalHistoryProvider(_id)),
              tile: (withdrawal) => WithdrawalTile(
                withdrawal: withdrawal,
                onTap: withdrawal.outcome.isFinal
                    ? null
                    : () => _open(OperationStatusScreen.withdrawal(withdrawalId: withdrawal.withdrawalId)),
              ),
              empty: 'No withdrawals yet.',
              onRetry: () => ref.invalidate(withdrawalHistoryProvider(_id)),
              onLoadMore: () => ref.read(withdrawalHistoryProvider(_id).notifier).loadMore(),
            ),
          },
        ],
      ),
    );
  }
}

class _BalanceCard extends StatelessWidget {
  const _BalanceCard({required this.wallet});

  final Wallet wallet;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final onColor = theme.colorScheme.onPrimaryContainer;
    return Card(
      color: theme.colorScheme.primaryContainer,
      child: Padding(
        padding: const EdgeInsets.all(20),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text('Available', style: theme.textTheme.labelLarge?.copyWith(color: onColor)),
            const SizedBox(height: 4),
            Text(
              formatTaka(wallet.availableBalance),
              key: const Key('availableBalance'),
              style: theme.textTheme.displaySmall?.copyWith(color: onColor, fontWeight: FontWeight.w600),
            ),
            const SizedBox(height: 12),
            Text('Balance ${formatTaka(wallet.balance)}', style: theme.textTheme.bodyMedium?.copyWith(color: onColor)),
            if (wallet.held > 0)
              Text(
                '${formatTaka(wallet.held)} on hold for payments in progress',
                style: theme.textTheme.bodySmall?.copyWith(color: onColor),
              ),
          ],
        ),
      ),
    );
  }
}

class _ActionButton extends StatelessWidget {
  const _ActionButton({required this.icon, required this.label, required this.onPressed});

  final IconData icon;
  final String label;
  final VoidCallback onPressed;

  @override
  Widget build(BuildContext context) => FilledButton.tonal(
    onPressed: onPressed,
    style: FilledButton.styleFrom(padding: const EdgeInsets.symmetric(vertical: 14)),
    child: Column(mainAxisSize: MainAxisSize.min, children: [Icon(icon), const SizedBox(height: 4), Text(label)]),
  );
}
