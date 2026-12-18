import 'dart:convert';

import '../../../core/storage/key_value_store.dart';

/// The ids of a wallet's top-ups that are still `Pending`, kept on the device (`StoreKeys.pendingTopUps`).
///
/// A top-up answers `202` and the card gateway answers later, sometimes after the top-up screen stopped waiting. The
/// screen records the id as soon as the request is accepted; the wallet screen re-reads each one
/// (`GET /api/top-ups/{id}`) and the id is removed once the top-up is `Completed` or `Declined`. Changes run one
/// after another, so two screens settling at once do not lose an id.
class PendingTopUps {
  PendingTopUps(this._store);

  final KeyValueStore _store;
  Future<void> _last = Future<void>.value();

  Future<List<String>> ids(String walletId) async {
    final raw = await _store.read(StoreKeys.pendingTopUps(walletId));
    if (raw == null) return const [];
    try {
      final Object? decoded = jsonDecode(raw);
      return decoded is List
          ? [
              for (final id in decoded)
                if (id is String) id,
            ]
          : const [];
    } on FormatException {
      return const [];
    }
  }

  Future<void> add(String walletId, String topUpId) =>
      _update(walletId, (ids) => ids.contains(topUpId) ? ids : [...ids, topUpId]);

  Future<void> remove(String walletId, String topUpId) => _update(
    walletId,
    (ids) => [
      for (final id in ids)
        if (id != topUpId) id,
    ],
  );

  Future<void> _update(String walletId, List<String> Function(List<String> ids) change) {
    final next = _last.then((_) async {
      final key = StoreKeys.pendingTopUps(walletId);
      final ids = change(await this.ids(walletId));
      if (ids.isEmpty) {
        await _store.delete(key);
      } else {
        await _store.write(key, jsonEncode(ids));
      }
    });
    _last = next.catchError((Object _) {});
    return next;
  }
}
