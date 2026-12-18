import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../domain/auth_session.dart';
import '../domain/mfa.dart';

/// The signed-in session (`null` = signed out). Always `null` when the app runs without login.
final authControllerProvider = AsyncNotifierProvider<AuthController, AuthSession?>(AuthController.new);

class AuthController extends AsyncNotifier<AuthSession?> {
  @override
  Future<AuthSession?> build() async {
    final repository = ref.watch(authRepositoryProvider);
    if (repository == null) return null;
    final subscription = repository.signedOut.listen((_) => state = const AsyncData(null));
    ref.onDispose(subscription.cancel);
    return repository.restore();
  }

  /// Throws an `ApiException` (wrong password, ...) for the form to show, or an [MfaChallenge] when a code is
  /// needed next ([completeMfa]); the state changes only on success.
  Future<void> signIn(String email, String password) async {
    final session = await ref.read(authRepositoryProvider)!.signIn(email, password);
    state = AsyncData(session);
  }

  Future<void> completeMfa(MfaChallenge challenge, String code, {bool rememberDevice = false}) async {
    final session = await ref
        .read(authRepositoryProvider)!
        .completeMfa(challenge, code, rememberDevice: rememberDevice);
    state = AsyncData(session);
  }

  Future<void> register(String email, String password, {String? name}) async {
    final session = await ref.read(authRepositoryProvider)!.register(email, password, name: name);
    state = AsyncData(session);
  }

  Future<void> signOut() async {
    await ref.read(authRepositoryProvider)?.signOut();
    state = const AsyncData(null);
  }
}
