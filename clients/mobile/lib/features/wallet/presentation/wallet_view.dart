import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/money/money.dart';
import '../../../core/ui/common_widgets.dart';
import '../../realtime/application/realtime_providers.dart';
import '../application/wallet_providers.dart';
import '../domain/wallet_models.dart';
import 'top_up_screen.dart';
import 'transfer_screen.dart';
import 'withdraw_screen.dart';

/// The verified customer's wallet: waits for it to open, then shows balance, actions and ledger.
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

class WalletOverviewView extends ConsumerWidget {
  const WalletOverviewView({super.key, required this.walletId});

  final String walletId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final overview = ref.watch(walletOverviewProvider(walletId));
    // Live updates: re-read balance and ledger on each push about this wallet (and after each reconnect).
    ref.listen(walletPushesProvider(walletId), (_, next) {
      if (next.hasValue) ref.invalidate(walletOverviewProvider(walletId));
    });
    Future<void> refresh() => ref.refresh(walletOverviewProvider(walletId).future);

    Future<void> open(Widget screen) async {
      await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => screen));
      ref.invalidate(walletOverviewProvider(walletId));
    }

    final data = overview.value;
    if (data == null) {
      return overview.hasError
          ? ErrorView(error: overview.error!, onRetry: () => ref.invalidate(walletOverviewProvider(walletId)))
          : const Center(child: CircularProgressIndicator());
    }
    return RefreshIndicator(
      onRefresh: refresh,
      child: ListView(
        padding: const EdgeInsets.all(16),
        children: [
          _BalanceCard(wallet: data.wallet),
          const SizedBox(height: 16),
          Row(
            children: [
              Expanded(
                child: _ActionButton(
                  icon: Icons.add_card,
                  label: 'Top up',
                  onPressed: () => open(TopUpScreen(walletId: walletId)),
                ),
              ),
              const SizedBox(width: 8),
              Expanded(
                child: _ActionButton(
                  icon: Icons.send_outlined,
                  label: 'Send',
                  onPressed: () => open(TransferScreen(fromWallet: data.wallet)),
                ),
              ),
              const SizedBox(width: 8),
              Expanded(
                child: _ActionButton(
                  icon: Icons.account_balance_outlined,
                  label: 'Withdraw',
                  onPressed: () => open(WithdrawScreen(wallet: data.wallet)),
                ),
              ),
            ],
          ),
          const SizedBox(height: 24),
          Text('Activity', style: Theme.of(context).textTheme.titleMedium),
          const SizedBox(height: 8),
          if (data.ledger.isEmpty)
            const Padding(
              padding: EdgeInsets.symmetric(vertical: 24),
              child: Text('No activity yet. Top up to get started.', textAlign: TextAlign.center),
            )
          else
            for (final entry in data.ledger) _LedgerTile(entry: entry),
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

class _LedgerTile extends StatelessWidget {
  const _LedgerTile({required this.entry});

  final LedgerEntry entry;

  @override
  Widget build(BuildContext context) {
    final credit = entry.amount > 0;
    return ListTile(
      contentPadding: EdgeInsets.zero,
      leading: CircleAvatar(child: Icon(credit ? Icons.south_west : Icons.north_east, size: 18)),
      title: Text(entry.label),
      subtitle: Text(formatDateTime(entry.createdOn)),
      trailing: Text(
        formatSignedTaka(entry.amount),
        style: TextStyle(fontWeight: FontWeight.w600, color: credit ? Colors.green.shade700 : null),
      ),
    );
  }
}
