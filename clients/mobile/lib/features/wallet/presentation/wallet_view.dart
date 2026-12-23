import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/money/money.dart';
import '../../../core/saga/saga.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/list_group.dart';
import '../../../core/ui/money_widgets.dart';
import '../../../core/ui/saga_line.dart';
import '../../../core/ui/shell.dart';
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
    return BandedScroll(
      header: const BandHeading('Your wallet'),
      lead: WaitingView(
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
    final tiles = MoneyTileRow(
      tiles: [
        MoneyTileButton(
          key: const Key('actionTopUp'),
          line: TransitLine.moneyIn,
          icon: Icons.add_card,
          label: 'Top up',
          onPressed: () => _open(TopUpScreen(walletId: _id)),
        ),
        MoneyTileButton(
          key: const Key('actionSend'),
          line: TransitLine.transfer,
          label: 'Send',
          onPressed: () => _open(TransferScreen(fromWallet: wallet)),
        ),
        MoneyTileButton(
          key: const Key('actionWithdraw'),
          line: TransitLine.withdrawal,
          label: 'Withdraw',
          onPressed: () => _open(WithdrawScreen(wallet: wallet)),
        ),
      ],
    );
    final moving = <Widget>[
      const SectionTitle('Move money', padding: EdgeInsets.fromLTRB(4, 24, 4, 12)),
      tiles,
      const SizedBox(height: 16),
      LiveLinePanel(operation: live, onFollow: _follow),
      if (topUps.isNotEmpty) ...[
        const SectionTitle('Top-ups'),
        ListGroup(
          children: [
            for (final topUp in topUps)
              TopUpTile(
                topUp: topUp,
                onTap: topUp.outcome.isFinal ? null : () => _open(OperationStatusScreen.topUp(topUpId: topUp.topUpId)),
                onCheck: () => ref.invalidate(pendingTopUpsProvider(_id)),
              ),
          ],
        ),
      ],
    ];
    final history = <Widget>[
      const SectionTitle('History'),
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
      const SizedBox(height: 12),
      Panel(
        padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 4),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: switch (_tab) {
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
        ),
      ),
    ];
    return LayoutBuilder(
      builder: (context, constraints) {
        // On a wide screen the history stands beside the ways to move money instead of under them.
        final twoColumns = constraints.maxWidth >= _twoColumnWidth;
        return RefreshIndicator(
          onRefresh: _refresh,
          child: BandedScroll(
            alwaysScrolls: true,
            maxWidth: twoColumns ? _wideWidth : maxContentWidth,
            uncovered: 72,
            header: const BandHeading('Your wallet'),
            lead: _Balance(wallet: wallet),
            children: twoColumns
                ? [
                    Row(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Expanded(
                          flex: 5,
                          child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: moving),
                        ),
                        const SizedBox(width: 24),
                        Expanded(
                          flex: 6,
                          child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: history),
                        ),
                      ],
                    ),
                  ]
                : [...moving, ...history],
          ),
        );
      },
    );
  }

  static const _twoColumnWidth = 900.0;
  static const _wideWidth = 1120.0;
}

/// The balance card: the balance at display scale on the balance gradient, with what is available and what is on
/// hold beneath.
class _Balance extends StatelessWidget {
  const _Balance({required this.wallet});

  final Wallet wallet;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final colors = context.colors;
    final on = colors.onBalance;
    return DecoratedBox(
      decoration: BoxDecoration(
        gradient: colors.balance,
        borderRadius: WalletRadii.cardBorder,
        boxShadow: cardShadow(colors),
      ),
      child: Padding(
        padding: const EdgeInsets.fromLTRB(20, 18, 20, 20),
        child: DefaultTextStyle.merge(
          style: TextStyle(color: on),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              // Led by what can be spent, as on web; the balance and what is held follow.
              Text('Available balance', style: WalletText.label.copyWith(color: on, fontSize: 14)),
              const SizedBox(height: 4),
              Semantics(
                label: 'Available balance ${formatTaka(wallet.availableBalance)}',
                excludeSemantics: true,
                // One figure on one line: with very large text it shrinks to the card rather than breaking.
                child: FittedBox(
                  fit: BoxFit.scaleDown,
                  alignment: Alignment.centerLeft,
                  child: Text(
                    formatTaka(wallet.availableBalance),
                    key: const Key('availableBalance'),
                    maxLines: 1,
                    style: theme.textTheme.displayMedium?.copyWith(color: on),
                  ),
                ),
              ),
              const SizedBox(height: 16),
              Wrap(
                spacing: 28,
                runSpacing: 10,
                children: [
                  _Figure(valueKey: const Key('balance'), label: 'Balance', value: wallet.balance),
                  _Figure(label: 'On hold', value: wallet.held),
                ],
              ),
              if (wallet.held > 0) ...[
                const SizedBox(height: 10),
                Text(
                  'Held for payments in progress until they arrive or are released.',
                  style: theme.textTheme.bodySmall?.copyWith(color: on),
                ),
              ],
            ],
          ),
        ),
      ),
    );
  }
}

class _Figure extends StatelessWidget {
  const _Figure({required this.label, required this.value, this.valueKey});

  final String label;
  final int value;

  /// On the figure's text, for tests that read it.
  final Key? valueKey;

  @override
  Widget build(BuildContext context) {
    final on = context.colors.onBalance;
    return Semantics(
      label: '$label ${formatTaka(value)}',
      excludeSemantics: true,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(label, style: WalletText.label.copyWith(color: on)),
          const SizedBox(height: 2),
          Text(
            formatTaka(value),
            key: valueKey,
            style: Theme.of(context).textTheme.titleLarge?.copyWith(color: on, fontFeatures: WalletFonts.tabular),
          ),
        ],
      ),
    );
  }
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
    final colors = context.colors;
    if (op == null) {
      return Panel(
        key: const Key('liveLine'),
        padding: const EdgeInsets.fromLTRB(16, 14, 16, 14),
        child: Row(
          children: [
            Icon(Icons.timeline, color: colors.muted, size: 22),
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
    final suspended = saga.outcome == SagaOutcome.suspended;
    final where = switch (saga.outcome) {
      SagaOutcome.moving => 'In progress, now at ${saga.currentStation}',
      SagaOutcome.arrived => 'Done at ${saga.currentStation}',
      SagaOutcome.suspended => 'Stopped${saga.reason == null ? ' at ${saga.currentStation}' : ' by ${saga.reason}'}',
    };
    final tappable = op.inFlight;
    final content = Padding(
      padding: const EdgeInsets.fromLTRB(16, 14, 16, 14),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              Expanded(
                child: Align(
                  alignment: Alignment.centerLeft,
                  child: LineChip(line: saga.line, label: op.label),
                ),
              ),
              const SizedBox(width: 12),
              Text(formatTaka(op.amount), style: WalletText.money.copyWith(color: colors.text(saga.line))),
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
                  style: theme.textTheme.bodyMedium?.copyWith(color: suspended ? colors.alertText : colors.muted),
                ),
              ),
              if (tappable) ...[
                Text('Follow', style: theme.textTheme.labelLarge),
                const Icon(Icons.chevron_right, size: 22),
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
      child: DecoratedBox(
        decoration: BoxDecoration(borderRadius: WalletRadii.cardBorder, boxShadow: cardShadow(colors)),
        child: Material(
          color: colors.card,
          clipBehavior: Clip.antiAlias,
          shape: RoundedRectangleBorder(
            borderRadius: WalletRadii.cardBorder,
            side: suspended ? BorderSide(color: colors.alert, width: 1.5) : BorderSide.none,
          ),
          child: InkWell(onTap: tappable ? () => onFollow(op) : null, child: content),
        ),
      ),
    );
  }
}
