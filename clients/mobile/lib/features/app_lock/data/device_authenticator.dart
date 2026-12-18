import 'package:flutter/services.dart';
import 'package:local_auth/local_auth.dart';

/// Asks the device owner to prove who they are: biometrics, falling back to the device credential (PIN, pattern,
/// password, passcode). Behind an interface so tests need no device.
abstract interface class DeviceAuthenticator {
  /// Whether the device can authenticate at all (biometrics enrolled or a screen lock set).
  Future<bool> isSupported();

  /// Shows the system prompt. `true` when the user passed; `false` when they cancelled or failed. Throws
  /// [DeviceAuthException] when the device cannot authenticate now (no screen lock, locked out, ...).
  Future<bool> authenticate(String reason);
}

class DeviceAuthException implements Exception {
  const DeviceAuthException(this.message);

  final String message;

  @override
  String toString() => 'DeviceAuthException($message)';
}

/// `local_auth`: BiometricPrompt on Android (needs `FlutterFragmentActivity` and `USE_BIOMETRIC`), LocalAuthentication
/// on iOS (needs `NSFaceIDUsageDescription`).
class LocalDeviceAuthenticator implements DeviceAuthenticator {
  LocalDeviceAuthenticator([LocalAuthentication? auth]) : _auth = auth ?? LocalAuthentication();

  final LocalAuthentication _auth;

  @override
  Future<bool> isSupported() async {
    try {
      return await _auth.isDeviceSupported();
    } on PlatformException {
      return false;
    } on MissingPluginException {
      return false;
    }
  }

  @override
  Future<bool> authenticate(String reason) async {
    try {
      // Not biometric only: the device credential is the fallback. Survives the app going to the background
      // while the prompt shows (the device-credential screen on Android is another activity).
      return await _auth.authenticate(localizedReason: reason, persistAcrossBackgrounding: true);
    } on LocalAuthException catch (e) {
      if (e.code == LocalAuthExceptionCode.userCanceled ||
          e.code == LocalAuthExceptionCode.systemCanceled ||
          e.code == LocalAuthExceptionCode.timeout) {
        return false;
      }
      throw DeviceAuthException(switch (e.code) {
        LocalAuthExceptionCode.noCredentialsSet || LocalAuthExceptionCode.noBiometricHardware =>
          'Set a screen lock (PIN, pattern or password) on this device first.',
        LocalAuthExceptionCode.temporaryLockout ||
        LocalAuthExceptionCode.biometricLockout => 'Too many attempts. Unlock the device, then try again.',
        _ => 'The device could not check who you are. Try again.',
      });
    } on PlatformException {
      throw const DeviceAuthException('The device could not check who you are. Try again.');
    }
  }
}
