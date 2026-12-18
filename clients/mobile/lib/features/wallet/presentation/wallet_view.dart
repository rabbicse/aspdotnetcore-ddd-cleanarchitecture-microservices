import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/money/money.dart';
import '../../../core/saga/saga.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/saga_line.dart';
import '../../../core/ui/theme.dart';
import '../../onboarding/domain/customer.dart';
import '../../onboarding/domain/kyc_saga.dart';
import '../../realtime/application/realtime_providers.dart';
import '../application/wallet_history.dart';
import '../application/wallet_providers.dart';
import '../domain/live_operation.dart';
import '../domain/wallet_models.dart';
import 'history_widgets.dart';
import 'operation_status_screen.dart';
import 'top_up_screen.dart';
import 'transfer_screen.dart';
import 'withdraw_screen.dart';

/// The verified customer's wallet: waits for it to open, then shows balance, the live line, actions and history.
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
      children: [
        WaitingView(
          icon: Icons.account_balance_wallet_outlined,
          title: 'You are verified',
          message: 'Opening your wallet. This takes a moment.',
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              SagaLine(
                saga: kycSaga(const Customer(id: '', firstName: '', lastName: '', status: KycStatus.verified)),
              ),
              const SizedBox(height: 16),
              const LinearProgressIndicator(),
            ],
          ),
        ),
      ],
    );
  }
}

/// Balance, the live line, actions, top-ups still being followed, and the history (activity, transfers, withdrawals).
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

  /// The live line reads the newest transfers and withdrawals whatever list is shown.
  Future<void> _reloadLiveLine() async {
    await Future.wait([
      if (_tab != HistoryTab.transfers) ref.read(transferHistoryProvider(_id).notifier).reload(),
      if (_tab != HistoryTab.withdrawals) ref.read(withdrawalHistoryProvider(_id).notifier).reload(),
    ]);
  }

  /// Re-reads everything the tab shows (after moving money, on a live push, on pull-to-refresh).
  Future<void> _reread() async {
    ref
      ..invalidate(walletProvider(_id))
      ..invalidate(pendingTopUpsProvider(_id));
    await Future.wait([_reloadHistory(), _reloadLiveLine()]);
  }

  Future<void> _refresh() async {
    try {
      await Future.wait([
        ref.refresh(walletProvider(_id).future),
        ref.refresh(pendingTopUpsProvider(_id).future),
        _reloadHistory(),
        _reloadLiveLine(),
      ]);
    } on Object {
      // Shown by the views that failed.
    }
  }

  Future<void> _open(Widget screen) async {
    await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => screen));
    await _reread();
  }

  void _follow(LiveOperation op) => _open(switch (op.kind) {
    OperationKind.topUp => OperationStatusScreen.topUp(topUpId: op.id),
    OperationKind.transfer => OperationStatusScreen.transfer(transferId: op.id),
    OperationKind.withdrawal => OperationStatusScreen.withdrawal(withdrawalId: op.id),
  });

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
    final live = pickLiveOperation(
      walletId: _id,
      topUps: topUps,
      transfers: ref.watch(transferHistoryProvider(_id)).value?.items.take(20).toList() ?? const [],
      withdrawals: ref.watch(withdrawalHistoryProvider(_id)).value?.items.take(20).toList() ?? const [],
    );
    final theme = Theme.of(context);
    return RefreshIndicator(
      onRefresh: _refresh,
      child: ListView(
        // Pull-to-refresh works even when the content is shorter than the screen.
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.fromLTRB(16, 20, 16, 32),
        children: [
          _Balance(wallet: wallet),
          const SizedBox(height: 20),
          LiveLinePanel(operation: live, onFollow: _follow),
          const SizedBox(height: 16),
          Row(
            children: [
              Expanded(
                child: _StationAction(
                  line: TransitLine.moneyIn,
                  icon: Icons.add_card,
                  label: 'Top up',
                  onPressed: () => _open(TopUpScreen(walletId: _id)),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: _StationAction(
                  line: TransitLine.transfer,
                  icon: Icons.north_east,
                  label: 'Send',
                  onPressed: () => _open(TransferScreen(fromWallet: wallet)),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: _StationAction(
                  line: TransitLine.withdrawal,
                  icon: Icons.account_balance_outlined,
                  label: 'Withdraw',
                  onPressed: () => _open(WithdrawScreen(wallet: wallet)),
                ),
              ),
            ],
          ),
          if (topUps.isNotEmpty) ...[
            const SectionTitle('Top-ups', padding: EdgeInsets.fromLTRB(4, 28, 4, 4)),
            for (final topUp in topUps)
              TopUpTile(
                topUp: topUp,
                onTap: topUp.outcome.isFinal ? null : () => _open(OperationStatusScreen.topUp(topUpId: topUp.topUpId)),
                onCheck: () => ref.invalidate(pendingTopUpsProvider(_id)),
              ),
          ],
          const SizedBox(height: 28),
          Semantics(header: true, child: Text('History', style: theme.textTheme.titleLarge)),
          const SizedBox(height: 12),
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

/// The balance at display scale, with what is available and what is on hold beneath.
class _Balance extends StatelessWidget {
  const _Balance({required this.wallet});

  final Wallet wallet;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Semantics(
          label: 'Balance ${formatTaka(wallet.balance)}',
          excludeSemantics: true,
          child: Text(formatTaka(wallet.balance), key: const Key('balance'), style: theme.textTheme.displayMedium),
        ),
        const SizedBox(height: 2),
        Text(stationCase('Balance in ${wallet.currency}'), style: TransitText.station),
        const SizedBox(height: 16),
        IntrinsicHeight(
          child: Row(
            children: [
              Expanded(
                child: _Figure(key: const Key('availableBalance'), label: 'Available', value: wallet.availableBalance),
              ),
              const VerticalDivider(width: 24),
              Expanded(
                child: _Figure(label: 'On hold', value: wallet.held),
              ),
            ],
          ),
        ),
        if (wallet.held > 0) ...[
          const SizedBox(height: 8),
          Text('Held for payments in progress until they arrive or are released.', style: theme.textTheme.bodySmall),
        ],
      ],
    );
  }
}

class _Figure extends StatelessWidget {
  const _Figure({super.key, required this.label, required this.value});

  final String label;
  final int value;

  @override
  Widget build(BuildContext context) => Semantics(
    label: '$label ${formatTaka(value)}',
    excludeSemantics: true,
    child: Text.rich(
      TextSpan(
        children: [
          TextSpan(text: '${stationCase(label)}\n', style: TransitText.station),
          TextSpan(text: formatTaka(value), style: Theme.of(context).textTheme.titleLarge),
        ],
      ),
    ),
  );
}

/// One of the three ways money moves: a porcelain-outlined station button with its line's ink.
class _StationAction extends StatelessWidget {
  const _StationAction({required this.line, required this.icon, required this.label, required this.onPressed});

  final TransitLine line;
  final IconData icon;
  final String label;
  final VoidCallback onPressed;

  @override
  Widget build(BuildContext context) => OutlinedButton(
    onPressed: onPressed,
    style: OutlinedButton.styleFrom(
      padding: const EdgeInsets.symmetric(vertical: 12, horizontal: 6),
      minimumSize: const Size(48, 76),
    ),
    child: Column(
      mainAxisSize: MainAxisSize.min,
      children: [
        Container(
          width: 22,
          height: 4,
          decoration: BoxDecoration(color: TransitColors.ink(line), borderRadius: BorderRadius.circular(2)),
        ),
        const SizedBox(height: 8),
        Icon(icon, size: 22),
        const SizedBox(height: 4),
        Text(label, maxLines: 1, overflow: TextOverflow.ellipsis),
      ],
    ),
  );
}

/// The live line under the balance: the newest operation in flight (or the last one, at its terminus).
class LiveLinePanel extends StatelessWidget {
  const LiveLinePanel({super.key, required this.operation, required this.onFollow});

  final LiveOperation? operation;
  final void Function(LiveOperation operation) onFollow;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final op = operation;
    if (op == null) {
      return Panel(
        key: const Key('liveLine'),
        padding: const EdgeInsets.fromLTRB(16, 14, 16, 14),
        child: Row(
          children: [
            const Icon(Icons.timeline, color: TransitColors.faint, size: 20),
            const SizedBox(width: 12),
            Expanded(
              child: Text(
                'Nothing on the line. Top up, send or withdraw and follow it here.',
                style: theme.textTheme.bodyMedium,
              ),
            ),
          ],
        ),
      );
    }
    final saga = op.saga;
    final where = switch (saga.outcome) {
      SagaOutcome.moving => 'Now at ${saga.currentStation}',
      SagaOutcome.arrived => 'Arrived at ${saga.currentStation}',
      SagaOutcome.suspended => 'Suspended at ${saga.currentStation}${saga.reason == null ? '' : ': ${saga.reason}'}',
    };
    final tappable = op.inFlight;
    final content = Padding(
      padding: const EdgeInsets.fromLTRB(16, 14, 16, 14),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              LineChip(line: saga.line, label: op.label),
              const Spacer(),
              Text.rich(TextSpan(text: formatTaka(op.amount)), style: TransitText.money),
            ],
          ),
          const SizedBox(height: 14),
          SagaLine(saga: saga),
          const SizedBox(height: 10),
          Row(
            children: [
              Expanded(
                child: Text(
                  where,
                  style: theme.textTheme.bodyMedium?.copyWith(
                    color: saga.outcome == SagaOutcome.suspended ? TransitColors.scarletText : TransitColors.muted,
                  ),
                ),
              ),
              if (tappable) ...[
                Text('Follow', style: theme.textTheme.labelLarge),
                const Icon(Icons.chevron_right, size: 20),
              ],
            ],
          ),
        ],
      ),
    );
    return Semantics(
      key: const Key('liveLine'),
      button: tappable,
      label: 'Live line: ${op.label}, ${formatTaka(op.amount)}. $where.${tappable ? ' Opens its status.' : ''}',
      excludeSemantics: true,
      onTap: tappable ? () => onFollow(op) : null,
      child: Material(
        color: TransitColors.surface,
        clipBehavior: Clip.antiAlias,
        shape: RoundedRectangleBorder(
          borderRadius: const BorderRadius.all(Radius.circular(8)),
          side: BorderSide(
            color: saga.outcome == SagaOutcome.suspended ? TransitColors.scarlet : TransitColors.hairline,
          ),
        ),
        child: InkWell(onTap: tappable ? () => onFollow(op) : null, child: content),
      ),
    );
  }
}
