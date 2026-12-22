import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/ui/brand.dart';
import '../core/ui/shell.dart';
import '../core/ui/tab_bar.dart';
import '../features/appearance/presentation/theme_button.dart';
import '../features/auth/application/auth_controller.dart';
import '../features/notifications/presentation/notifications_screen.dart';
import '../features/onboarding/application/onboarding_providers.dart';
import '../features/onboarding/presentation/documents_screen.dart';
import '../features/onboarding/presentation/kyc_status_view.dart';
import '../features/security/presentation/security_screen.dart';
import '../features/wallet/presentation/wallet_view.dart';
import 'developer_panel.dart';
import 'providers.dart';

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
    WalletTab(icon: Icons.account_balance_wallet_outlined, selectedIcon: Icons.account_balance_wallet, label: 'Wallet'),
    WalletTab(icon: Icons.badge_outlined, selectedIcon: Icons.badge, label: 'Identity'),
    WalletTab(icon: Icons.mail_outline, selectedIcon: Icons.mail, label: 'Inbox'),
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
    final wide = MediaQuery.sizeOf(context).width >= railBreakpoint;
    void select(int i) => setState(() => _tab = i);
    return WalletScaffold(
      appBar: WalletAppBar(
        title: const Wordmark(),
        actions: [
          const ThemeButton(),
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
        ],
      ),
      // On a tablet the destinations stand in a rail beside the content; on a phone, in the bottom bar.
      body: wide
          ? Row(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                WalletRail(tabs: _tabs, selectedIndex: _tab, onSelected: select),
                Expanded(
                  child: MediaQuery.removePadding(context: context, removeLeft: true, child: body),
                ),
              ],
            )
          : body,
      bottomNavigationBar: wide ? null : WalletTabBar(tabs: _tabs, selectedIndex: _tab, onSelected: select),
    );
  }
}

enum _MenuItem { security, signOut }
