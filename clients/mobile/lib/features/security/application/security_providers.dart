import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../auth/domain/mfa.dart';

/// Whether MFA is on and how many recovery codes are left; re-read after every change.
final mfaStatusProvider = FutureProvider.autoDispose<MfaStatus>(
  (ref) => ref.watch(chabiAccountApiProvider)!.mfaStatus(),
);

/// Whether this device can authenticate its owner (biometrics or a screen lock), for the app-lock switch.
final deviceAuthSupportedProvider = FutureProvider.autoDispose<bool>(
  (ref) => ref.watch(deviceAuthenticatorProvider).isSupported(),
);
