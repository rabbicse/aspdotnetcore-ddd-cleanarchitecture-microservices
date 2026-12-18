import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/ui/brand.dart';
import '../core/ui/station_tab_bar.dart';
import '../features/auth/application/auth_controller.dart';
import '../features/notifications/presentation/notifications_screen.dart';
import '../features/onboarding/application/onboarding_providers.dart';
import '../features/onboarding/presentation/documents_screen.dart';
import '../features/onboarding/presentation/kyc_status_view.dart';
import '../features/security/presentation/security_screen.dart';
import '../features/wallet/presentation/wallet_view.dart';
import 'developer_panel.dart';
import 'providers.dart';
import '../core/ui/common_widgets.dart';

/// The registered customer's home: wallet (or KYC status until verified), identity (KYC and documents) and inbox.
class HomeScreen extends ConsumerStatefulWidget {
  const HomeScreen({super.key, required this.customerId});

  final String customerId;

  @override
  ConsumerState<HomeScreen> createState() => _HomeScreenState();
}

class _HomeScreenState extends ConsumerState<HomeScreen> {
  int _tab = 0;

  static const _tabs = [
    StationTab(icon: Icons.account_balance_wallet_outlined, label: 'Wallet'),
    StationTab(icon: Icons.badge_outlined, label: 'Identity'),
    StationTab(icon: Icons.mail_outline, label: 'Inbox'),
  ];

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
          FilledButton(onPressed: () => Navigator.pop(context, true), child: const Text('Start over')),
        ],
      ),
    );
    if (confirmed ?? false) await ref.read(customerIdProvider.notifier).forget();
  }

  @override
  Widget build(BuildContext context) {
    final requiresLogin = ref.watch(appConfigProvider).requiresLogin;
    final id = widget.customerId;
    final body = switch (_tab) {
      0 => KycStatusView(
        customerId: id,
        verified: (_) => WalletView(customerId: id),
      ),
      1 => DocumentsScreen(customerId: id),
      _ => NotificationsScreen(customerId: id),
    };
    return Scaffold(
      appBar: AppBar(
        title: const Wordmark(),
        actions: [
          const DeveloperButton(),
          if (requiresLogin)
            PopupMenuButton<_MenuItem>(
              key: const Key('accountMenu'),
              tooltip: 'Account',
              icon: const Icon(Icons.account_circle_outlined),
              position: PopupMenuPosition.under,
              onSelected: (item) => switch (item) {
                _MenuItem.security => Navigator.of(
                  context,
                ).push<void>(MaterialPageRoute(builder: (_) => const SecurityScreen())),
                _MenuItem.signOut => _leave(),
              },
              itemBuilder: (context) => const [
                PopupMenuItem(
                  value: _MenuItem.security,
                  child: ListTile(leading: Icon(Icons.shield_outlined), title: Text('Security')),
                ),
                PopupMenuItem(
                  value: _MenuItem.signOut,
                  child: ListTile(leading: Icon(Icons.logout), title: Text('Sign out')),
                ),
              ],
            )
          else
            IconButton(tooltip: 'Start over', icon: const Icon(Icons.restart_alt), onPressed: _leave),
          const SizedBox(width: 4),
        ],
      ),
      body: ContentWidth(child: SafeArea(bottom: false, child: body)),
      bottomNavigationBar: StationTabBar(tabs: _tabs, selectedIndex: _tab, onSelected: (i) => setState(() => _tab = i)),
    );
  }
}

enum _MenuItem { security, signOut }
