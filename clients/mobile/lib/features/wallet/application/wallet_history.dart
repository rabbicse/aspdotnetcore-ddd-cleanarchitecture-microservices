import 'dart:math' as math;

import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../data/wallet_api.dart';
import '../domain/wallet_models.dart';

/// How many items one "load more" asks for, and the most the API returns in one request (`limit` 1..500).
const historyPageSize = 50;
const historyMaxLimit = 500;

/// What a history list has loaded so far.
class HistoryPage<T> {
  const HistoryPage({required this.items, required this.hasMore, this.loadingMore = false, this.loadMoreError});

  /// Newest first.
  final List<T> items;

  /// Whether the last page came back full, so there may be more.
  final bool hasMore;
  final bool loadingMore;

  /// Why the last "load more" failed (the items loaded before stay).
  final Object? loadMoreError;

  HistoryPage<T> copyWith({bool? loadingMore, Object? loadMoreError}) => HistoryPage(
    items: items,
    hasMore: hasMore,
    loadingMore: loadingMore ?? this.loadingMore,
    loadMoreError: loadMoreError,
  );
}

typedef HistoryFetch<T> = Future<List<T>> Function(WalletApi api, String walletId, int offset, int limit);

/// One of a wallet's history lists, newest first, loaded a page at a time.
///
/// Transfers and withdrawals page with `offset`; an item that arrives between two pages shifts the next page by one,
/// so items already shown are dropped by id. The ledger has no `offset`: "load more" asks again from the newest with a
/// larger `limit`, up to 500. [reload] (pull-to-refresh, a live push) re-reads from the newest as many as are shown.
class HistoryController<T> extends AsyncNotifier<HistoryPage<T>> {
  HistoryController(this.walletId, {required this.fetch, required this.idOf, required this.offsetPaging});

  final String walletId;
  final HistoryFetch<T> fetch;
  final String Function(T item) idOf;
  final bool offsetPaging;

  @override
  Future<HistoryPage<T>> build() => _read(ref.watch(walletApiProvider), historyPageSize);

  Future<HistoryPage<T>> _read(WalletApi api, int limit) async {
    final items = await fetch(api, walletId, 0, limit);
    return HistoryPage(items: items, hasMore: _hasMore(items.length, limit));
  }

  bool _hasMore(int received, int limit) => received == limit && (offsetPaging || limit < historyMaxLimit);

  /// Re-reads from the newest, keeping what is shown until the answer arrives (a failure keeps it as it is).
  Future<void> reload() async {
    final shown = state.value?.items.length ?? 0;
    try {
      final page = await _read(ref.read(walletApiProvider), shown.clamp(historyPageSize, historyMaxLimit));
      if (ref.mounted) state = AsyncData(page);
    } on Object catch (error, stackTrace) {
      if (ref.mounted && !state.hasValue) state = AsyncError(error, stackTrace);
    }
  }

  /// Loads the next (older) page.
  Future<void> loadMore() async {
    final current = state.value;
    if (current == null || !current.hasMore || current.loadingMore) return;
    state = AsyncData(current.copyWith(loadingMore: true));
    final api = ref.read(walletApiProvider);
    try {
      final HistoryPage<T> next;
      if (offsetPaging) {
        final page = await fetch(api, walletId, current.items.length, historyPageSize);
        final shown = {for (final item in current.items) idOf(item)};
        next = HistoryPage(
          items: [...current.items, ...page.where((item) => !shown.contains(idOf(item)))],
          hasMore: page.length == historyPageSize,
        );
      } else {
        next = await _read(api, math.min(current.items.length + historyPageSize, historyMaxLimit));
      }
      if (ref.mounted) state = AsyncData(next);
    } on Object catch (error) {
      if (ref.mounted) state = AsyncData(current.copyWith(loadMoreError: error));
    }
  }
}

/// The wallet's ledger entries (`GET .../ledger?limit=`).
final ledgerHistoryProvider = AsyncNotifierProvider.autoDispose
    .family<HistoryController<LedgerEntry>, HistoryPage<LedgerEntry>, String>(
      (walletId) => HistoryController(
        walletId,
        fetch: (api, id, offset, limit) => api.ledger(id, limit: limit),
        idOf: (entry) => entry.entryId,
        offsetPaging: false,
      ),
    );

/// The wallet's transfers, sent and received (`GET .../transfers?limit=&offset=`).
final transferHistoryProvider = AsyncNotifierProvider.autoDispose
    .family<HistoryController<Transfer>, HistoryPage<Transfer>, String>(
      (walletId) => HistoryController(
        walletId,
        fetch: (api, id, offset, limit) => api.transfers(id, limit: limit, offset: offset),
        idOf: (transfer) => transfer.transferId,
        offsetPaging: true,
      ),
    );

/// The wallet's withdrawals (`GET .../withdrawals?limit=&offset=`).
final withdrawalHistoryProvider = AsyncNotifierProvider.autoDispose
    .family<HistoryController<Withdrawal>, HistoryPage<Withdrawal>, String>(
      (walletId) => HistoryController(
        walletId,
        fetch: (api, id, offset, limit) => api.withdrawals(id, limit: limit, offset: offset),
        idOf: (withdrawal) => withdrawal.withdrawalId,
        offsetPaging: true,
      ),
    );
