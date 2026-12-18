import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../../core/storage/key_value_store.dart';
import '../data/device_authenticator.dart';

class AppLockState {
  const AppLockState({required this.enabled, required this.locked});

  /// The user turned the lock on (Security screen).
  final bool enabled;

  /// The app is hidden behind the lock screen until the device owner authenticates.
  final bool locked;
}

/// The opt-in app lock: when on, the app asks for biometrics or the device credential on launch and when it comes
/// back after `AppConfig.appLockAfter` in the background. Off, and never read, without login (`AUTH_MODE=none`).
final appLockProvider = AsyncNotifierProvider<AppLockController, AppLockState>(AppLockController.new);

class AppLockController extends AsyncNotifier<AppLockState> {
  DateTime? _backgroundedAt;
  bool _authenticating = false;

  DeviceAuthenticator get _authenticator => ref.read(deviceAuthenticatorProvider);

  @override
  Future<AppLockState> build() async {
    if (!ref.watch(appConfigProvider).requiresLogin) return const AppLockState(enabled: false, locked: false);
    final enabled = await ref.watch(keyValueStoreProvider).read(StoreKeys.appLock) == 'on';
    return AppLockState(enabled: enabled, locked: enabled);
  }

  bool get _enabled => state.value?.enabled ?? false;

  /// Shows the system prompt; unlocks on success. Throws [DeviceAuthException] (shown by the lock screen).
  Future<bool> unlock() async {
    final ok = await _prompt('Unlock Digital Wallet');
    if (ok) state = AsyncData(AppLockState(enabled: _enabled, locked: false));
    return ok;
  }

  /// Turns the lock on once the user has proved the device can unlock it. `false` when they cancelled.
  Future<bool> enable() async {
    if (!await _authenticator.isSupported()) {
      throw const DeviceAuthException('Set a screen lock (PIN, pattern or password) on this device first.');
    }
    if (!await _prompt('Turn on the app lock')) return false;
    await ref.read(keyValueStoreProvider).write(StoreKeys.appLock, 'on');
    state = const AsyncData(AppLockState(enabled: true, locked: false));
    return true;
  }

  Future<void> disable() async {
    await ref.read(keyValueStoreProvider).delete(StoreKeys.appLock);
    state = const AsyncData(AppLockState(enabled: false, locked: false));
  }

  /// The app went to the background. Ignored while the system prompt itself is showing (Android's device-credential
  /// screen is another activity, so asking pauses the app).
  void onBackground() {
    if (_authenticating) return;
    _backgroundedAt ??= ref.read(clockProvider)();
  }

  /// The app is back in the foreground: locks it when it stayed away long enough.
  void onForeground() {
    final since = _backgroundedAt;
    _backgroundedAt = null;
    if (_authenticating || since == null || !_enabled) return;
    if (ref.read(clockProvider)().difference(since) >= ref.read(appConfigProvider).appLockAfter) {
      state = const AsyncData(AppLockState(enabled: true, locked: true));
    }
  }

  Future<bool> _prompt(String reason) async {
    _authenticating = true;
    try {
      return await _authenticator.authenticate(reason);
    } finally {
      _authenticating = false;
      _backgroundedAt = null;
    }
  }
}
