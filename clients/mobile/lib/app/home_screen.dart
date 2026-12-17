import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../features/auth/application/auth_controller.dart';
import '../features/notifications/presentation/notifications_screen.dart';
import '../features/onboarding/application/onboarding_providers.dart';
import '../features/onboarding/presentation/documents_screen.dart';
import '../features/onboarding/presentation/kyc_status_view.dart';
import '../features/wallet/presentation/wallet_view.dart';
import 'providers.dart';

/// The registered customer's home: wallet (or KYC status until verified), documents and inbox.
class HomeScreen extends ConsumerStatefulWidget {
  const HomeScreen({super.key, required this.customerId});

  final String customerId;

  @override
  ConsumerState<HomeScreen> createState() => _HomeScreenState();
}

class _HomeScreenState extends ConsumerState<HomeScreen> {
  int _tab = 0;

  Future<void> _leave() async {
    if (ref.read(appConfigProvider).requiresLogin) {
      await ref.read(authControllerProvider.notifier).signOut();
      return;
    }
    final confirmed = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Start over?'),
        content: const Text(
          'This phone forgets your customer id and you can register again. '
          'Nothing is deleted on the server.',
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('Cancel')),
          TextButton(onPressed: () => Navigator.pop(context, true), child: const Text('Start over')),
        ],
      ),
    );
    if (confirmed ?? false) await ref.read(customerIdProvider.notifier).forget();
  }

  @override
  Widget build(BuildContext context) {
    final requiresLogin = ref.watch(appConfigProvider).requiresLogin;
    final id = widget.customerId;
    final (title, body) = switch (_tab) {
      0 => (
        'Wallet',
        KycStatusView(
          customerId: id,
          verified: (_) => WalletView(customerId: id),
        ),
      ),
      1 => ('Documents', DocumentsScreen(customerId: id)),
      _ => ('Inbox', NotificationsScreen(customerId: id)),
    };
    return Scaffold(
      appBar: AppBar(
        title: Text(title),
        actions: [
          IconButton(
            tooltip: requiresLogin ? 'Sign out' : 'Start over',
            icon: Icon(requiresLogin ? Icons.logout : Icons.restart_alt),
            onPressed: _leave,
          ),
        ],
      ),
      body: SafeArea(child: body),
      bottomNavigationBar: NavigationBar(
        selectedIndex: _tab,
        onDestinationSelected: (i) => setState(() => _tab = i),
        destinations: const [
          NavigationDestination(icon: Icon(Icons.account_balance_wallet_outlined), label: 'Wallet'),
          NavigationDestination(icon: Icon(Icons.badge_outlined), label: 'Documents'),
          NavigationDestination(icon: Icon(Icons.mail_outline), label: 'Inbox'),
        ],
      ),
    );
  }
}
