import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:wallet_mobile/app/providers.dart';
import 'package:wallet_mobile/core/config/app_config.dart';
import 'package:wallet_mobile/core/storage/key_value_store.dart';
import 'package:wallet_mobile/features/app_lock/application/app_lock_controller.dart';
import 'package:wallet_mobile/features/app_lock/data/device_authenticator.dart';

import '../helpers/test_app.dart';

void main() {
  late InMemoryKeyValueStore store;
  late FakeDeviceAuthenticator authenticator;
  late DateTime now;

  ProviderContainer container({AuthMode authMode = AuthMode.chabi}) {
    final c = ProviderContainer(
      overrides: [
        appConfigProvider.overrideWithValue(testConfig(authMode: authMode)),
        keyValueStoreProvider.overrideWithValue(store),
        deviceAuthenticatorProvider.overrideWithValue(authenticator),
        clockProvider.overrideWithValue(() => now),
      ],
    );
    addTearDown(c.dispose);
    return c;
  }

  setUp(() {
    store = InMemoryKeyValueStore();
    authenticator = FakeDeviceAuthenticator();
    now = DateTime.utc(2026, 12, 18, 9);
  });

  test('off by default; turning it on asks once and remembers it', () async {
    final c = container();
    expect((await c.read(appLockProvider.future)).enabled, isFalse);

    expect(await c.read(appLockProvider.notifier).enable(), isTrue);

    expect(authenticator.prompts, 1);
    expect(store.values[StoreKeys.appLock], 'on');
    expect(c.read(appLockProvider).value!.locked, isFalse);
  });

  test('a cancelled prompt leaves it off', () async {
    authenticator.result = false;
    final c = container();
    await c.read(appLockProvider.future);

    expect(await c.read(appLockProvider.notifier).enable(), isFalse);
    expect(store.values, isEmpty);
  });

  test('a device without a screen lock cannot turn it on', () async {
    authenticator.supported = false;
    final c = container();
    await c.read(appLockProvider.future);

    await expectLater(c.read(appLockProvider.notifier).enable(), throwsA(isA<DeviceAuthException>()));
    expect(authenticator.prompts, 0);
  });

  test('when on, the app starts locked and unlocks after the prompt', () async {
    store.values[StoreKeys.appLock] = 'on';
    final c = container();
    expect((await c.read(appLockProvider.future)).locked, isTrue);

    authenticator.result = false;
    expect(await c.read(appLockProvider.notifier).unlock(), isFalse);
    expect(c.read(appLockProvider).value!.locked, isTrue);

    authenticator.result = true;
    expect(await c.read(appLockProvider.notifier).unlock(), isTrue);
    expect(c.read(appLockProvider).value!.locked, isFalse);
  });

  test('locks again only after the configured time in the background', () async {
    store.values[StoreKeys.appLock] = 'on';
    final c = container();
    await c.read(appLockProvider.future);
    final lock = c.read(appLockProvider.notifier);
    await lock.unlock();

    lock.onBackground();
    now = now.add(const Duration(minutes: 1));
    lock.onForeground();
    expect(c.read(appLockProvider).value!.locked, isFalse);

    lock.onBackground();
    now = now.add(const Duration(minutes: 2));
    lock.onForeground();
    expect(c.read(appLockProvider).value!.locked, isTrue);
  });

  test('turned off, it never locks; without login it is never read', () async {
    final c = container();
    await c.read(appLockProvider.future);
    final lock = c.read(appLockProvider.notifier);
    lock.onBackground();
    now = now.add(const Duration(hours: 1));
    lock.onForeground();
    expect(c.read(appLockProvider).value!.locked, isFalse);

    store.values[StoreKeys.appLock] = 'on';
    final none = container(authMode: AuthMode.none);
    final state = await none.read(appLockProvider.future);
    expect(state.enabled, isFalse);
    expect(state.locked, isFalse);
  });
}
