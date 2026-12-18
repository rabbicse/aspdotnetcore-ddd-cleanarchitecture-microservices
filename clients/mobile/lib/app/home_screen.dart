import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../features/auth/application/auth_controller.dart';
import '../features/notifications/presentation/notifications_screen.dart';
import '../features/onboarding/application/onboarding_providers.dart';
import '../features/onboarding/presentation/documents_screen.dart';
import '../features/onboarding/presentation/kyc_status_view.dart';
import '../features/security/presentation/security_screen.dart';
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
          if (requiresLogin)
            PopupMenuButton<_MenuItem>(
              key: const Key('accountMenu'),
              tooltip: 'Account',
              icon: const Icon(Icons.account_circle_outlined),
              onSelected: (item) => switch (item) {
                _MenuItem.security => Navigator.of(
                  context,
                ).push<void>(MaterialPageRoute(builder: (_) => const SecurityScreen())),
                _MenuItem.signOut => _leave(),
              },
              itemBuilder: (context) => const [
                PopupMenuItem(
                  value: _MenuItem.security,
                  child: ListTile(leading: Icon(Icons.security), title: Text('Security')),
                ),
                PopupMenuItem(
                  value: _MenuItem.signOut,
                  child: ListTile(leading: Icon(Icons.logout), title: Text('Sign out')),
                ),
              ],
            )
          else
            IconButton(tooltip: 'Start over', icon: const Icon(Icons.restart_alt), onPressed: _leave),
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

enum _MenuItem { security, signOut }
