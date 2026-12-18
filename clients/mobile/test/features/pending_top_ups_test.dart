import 'package:flutter_test/flutter_test.dart';
import 'package:wallet_mobile/core/storage/key_value_store.dart';
import 'package:wallet_mobile/features/wallet/data/pending_top_ups.dart';

void main() {
  test('keeps pending top-up ids per wallet until each is removed', () async {
    final store = InMemoryKeyValueStore();
    final pending = PendingTopUps(store);

    await Future.wait([pending.add('w1', 't1'), pending.add('w1', 't2'), pending.add('w2', 't3')]);
    await pending.add('w1', 't1'); // already there

    expect(await pending.ids('w1'), ['t1', 't2']);
    expect(await pending.ids('w2'), ['t3']);

    await pending.remove('w1', 't1');
    expect(await pending.ids('w1'), ['t2']);
    await pending.remove('w1', 't2');
    expect(await pending.ids('w1'), isEmpty);
    expect(store.values.containsKey(StoreKeys.pendingTopUps('w1')), isFalse);
  });

  test('a corrupt value reads as nothing pending', () async {
    final pending = PendingTopUps(InMemoryKeyValueStore({StoreKeys.pendingTopUps('w1'): 'not json'}));
    expect(await pending.ids('w1'), isEmpty);
  });
}
