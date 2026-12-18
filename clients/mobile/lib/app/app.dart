import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/ui/brand.dart';
import '../core/ui/common_widgets.dart';
import '../core/ui/theme.dart';
import '../features/app_lock/presentation/app_lock_gate.dart';
import '../features/auth/application/auth_controller.dart';
import '../features/auth/presentation/sign_in_screen.dart';
import '../features/onboarding/application/onboarding_providers.dart';
import '../features/onboarding/presentation/register_customer_screen.dart';
import 'home_screen.dart';
import 'providers.dart';

class WalletApp extends StatelessWidget {
  const WalletApp({super.key});

  @override
  Widget build(BuildContext context) {
    final theme = transitTheme;
    return MaterialApp(
      title: productName,
      debugShowCheckedModeBanner: false,
      // One dark world: the same theme whatever the system setting.
      theme: theme,
      darkTheme: theme,
      themeMode: ThemeMode.dark,
      builder: (context, child) => AppLockGate(child: child ?? const SizedBox.shrink()),
      home: const AppGate(),
    );
  }
}

/// Picks the first screen: sign in (Chabi mode), register as a customer, or home.
class AppGate extends ConsumerWidget {
  const AppGate({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final requiresLogin = ref.watch(appConfigProvider).requiresLogin;
    // Signed out (by the user or by a refused refresh) while a screen is pushed on top: back to the gate's screen.
    ref.listen(authControllerProvider, (previous, next) {
      if (previous?.value != null && next.hasValue && next.value == null) {
        Navigator.of(context).popUntil((route) => route.isFirst);
      }
    });
    final session = ref.watch(authControllerProvider);
    if (session.isLoading) return const _Splash();
    if (requiresLogin && session.value == null) return const SignInScreen();

    final customerId = ref.watch(customerIdProvider);
    return switch (customerId) {
      AsyncData(value: final id?) => HomeScreen(key: ValueKey(id), customerId: id),
      AsyncData() => RegisterCustomerScreen(
        onSignOut: requiresLogin ? () => ref.read(authControllerProvider.notifier).signOut() : null,
      ),
      AsyncError(:final error) => Scaffold(
        body: ErrorView(error: error, onRetry: () => ref.invalidate(customerIdProvider)),
      ),
      _ => const _Splash(),
    };
  }
}

class _Splash extends StatelessWidget {
  const _Splash();

  @override
  Widget build(BuildContext context) => const Scaffold(
    body: Center(
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          Wordmark(large: true),
          SizedBox(height: 28),
          SizedBox(width: 120, child: LinearProgressIndicator()),
        ],
      ),
    ),
  );
}
