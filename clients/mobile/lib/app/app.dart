import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/ui/common_widgets.dart';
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
    const seed = Color(0xFF0B6E4F);
    return MaterialApp(
      title: 'Wallet',
      debugShowCheckedModeBanner: false,
      theme: ThemeData(colorSchemeSeed: seed, useMaterial3: true),
      darkTheme: ThemeData(colorSchemeSeed: seed, brightness: Brightness.dark, useMaterial3: true),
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
  Widget build(BuildContext context) => const Scaffold(body: Center(child: CircularProgressIndicator()));
}
