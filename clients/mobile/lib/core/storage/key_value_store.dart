import 'package:flutter_secure_storage/flutter_secure_storage.dart';

/// Small persistent values: tokens and the customer id. Backed by the Keychain / Keystore on devices.
abstract interface class KeyValueStore {
  Future<String?> read(String key);
  Future<void> write(String key, String value);
  Future<void> delete(String key);
}

class SecureKeyValueStore implements KeyValueStore {
  SecureKeyValueStore([FlutterSecureStorage? storage])
    : _storage = storage ?? const FlutterSecureStorage(aOptions: android, iOptions: ios);

  /// Android: flutter_secure_storage 10+'s default ciphers (an AES-GCM data key wrapped with RSA-OAEP in the
  /// Android Keystore). Jetpack Security's `encryptedSharedPreferences` is deprecated and no longer recommended by
  /// the package; data written by it is migrated on first read (`migrateOnAlgorithmChange`, on by default). A value
  /// that cannot be decrypted (e.g. restored from a backup onto another device) is dropped, not fatal
  /// (`resetOnError`): the user signs in again. Auto Backup is off in the manifest for the same reason.
  static const android = AndroidOptions();

  /// iOS: readable once the device was unlocked after boot (also while it is locked again), never synced to
  /// iCloud Keychain and never restored onto another device.
  static const ios = IOSOptions(accessibility: KeychainAccessibility.first_unlock_this_device);

  final FlutterSecureStorage _storage;

  @override
  Future<String?> read(String key) => _storage.read(key: key);

  @override
  Future<void> write(String key, String value) => _storage.write(key: key, value: value);

  @override
  Future<void> delete(String key) => _storage.delete(key: key);
}

/// For tests and previews.
class InMemoryKeyValueStore implements KeyValueStore {
  InMemoryKeyValueStore([Map<String, String>? values]) : values = {...?values};

  final Map<String, String> values;

  @override
  Future<String?> read(String key) async => values[key];

  @override
  Future<void> write(String key, String value) async => values[key] = value;

  @override
  Future<void> delete(String key) async => values.remove(key);
}

/// Keys used in the store.
abstract final class StoreKeys {
  static const customerId = 'customer_id';
  static const session = 'chabi_session';

  /// Chabi's device token (`chd_…`) from the first sign-in on this phone, sent as `device_token` with every later
  /// sign-in so Chabi knows the device (no new-device email; "remember this device" at the MFA step). It names the
  /// device, not the session: it survives sign-out.
  static const deviceToken = 'chabi_device_token';

  /// `on` when the user turned the app lock on (biometrics or the device credential). A device setting: it
  /// survives sign-out.
  static const appLock = 'app_lock';

  /// `system`, `light` or `dark` (nothing saved: `system`). A device setting: it survives sign-out.
  static const themeMode = 'theme_mode';

  /// A JSON array of the ids of a wallet's top-ups still waiting for the card gateway, so the app can follow them
  /// after the top-up screen gave up waiting (or was left); an id is dropped once its top-up is final.
  static String pendingTopUps(String walletId) => 'pending_top_ups_$walletId';
}
