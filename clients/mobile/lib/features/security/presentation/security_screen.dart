import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../../core/http/api_exception.dart';
import '../../../core/saga/saga.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/shell.dart';
import '../../../core/ui/list_group.dart';
import '../../../core/ui/theme.dart';
import '../../app_lock/application/app_lock_controller.dart';
import '../../app_lock/data/device_authenticator.dart';
import '../../auth/application/auth_controller.dart';
import '../../auth/domain/mfa.dart';
import '../application/security_providers.dart';
import 'change_password_screen.dart';
import 'totp_screens.dart';

/// The signed-in user's security settings (only with `AUTH_MODE=chabi`): two-step verification with an
/// authenticator app and recovery codes, the password, the app lock, and sign-out.
class SecurityScreen extends ConsumerWidget {
  const SecurityScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final email = ref.watch(authControllerProvider).value?.email;
    final theme = Theme.of(context);
    return WalletScaffold(
      appBar: const WalletAppBar(),
      body: RefreshIndicator(
        onRefresh: () => ref.refresh(mfaStatusProvider.future),
        child: BandedScroll(
          alwaysScrolls: true,
          maxWidth: 640,
          header: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              const BandHeading('Security'),
              if (email != null) ...[
                const SizedBox(height: 6),
                Row(
                  children: [
                    Icon(Icons.person_outline, color: context.colors.onHeaderMuted, size: 20),
                    const SizedBox(width: 8),
                    Expanded(
                      child: Text(
                        email,
                        style: theme.textTheme.bodyLarge?.copyWith(color: context.colors.onHeaderMuted),
                      ),
                    ),
                  ],
                ),
              ],
            ],
          ),
          children: [
            const SectionTitle('Two-step verification', padding: EdgeInsets.fromLTRB(4, 20, 4, 10)),
            const ListGroup(children: [_MfaSection()]),
            const SectionTitle('Password', padding: EdgeInsets.fromLTRB(4, 24, 4, 10)),
            ListGroup(
              children: [
                ListTile(
                  key: const Key('changePassword'),
                  leading: const Icon(Icons.password),
                  title: const Text('Change password'),
                  subtitle: const Text('Signs out your other devices'),
                  trailing: Icon(Icons.chevron_right, color: context.colors.fg),
                  onTap: () async {
                    final changed = await Navigator.of(
                      context,
                    ).push<bool>(MaterialPageRoute(builder: (_) => const ChangePasswordScreen()));
                    if ((changed ?? false) && context.mounted) {
                      showMessage(context, 'Password changed. Your other devices are signed out.');
                    }
                  },
                ),
              ],
            ),
            const SectionTitle('This device', padding: EdgeInsets.fromLTRB(4, 24, 4, 10)),
            const ListGroup(children: [_AppLockTile()]),
            const SizedBox(height: 28),
            OutlinedButton.icon(
              key: const Key('signOut'),
              icon: const Icon(Icons.logout),
              label: const Text('Sign out'),
              onPressed: () => ref.read(authControllerProvider.notifier).signOut(),
            ),
          ],
        ),
      ),
    );
  }
}

/// A user-facing message for the errors of Chabi's self-service endpoints.
String describeSecurityError(Object error) => switch (error) {
  ApiException(code: 'invalid_credentials') => 'Wrong password.',
  ApiException(code: 'invalid_mfa_code') => 'That code is wrong or was already used.',
  ApiException(code: 'mfa_unavailable') => 'Two-step verification is not available on this server.',
  ApiException(code: 'mfa_not_started') => 'The setup expired. Start again.',
  ApiException(code: 'mfa_already_enabled') => 'Two-step verification is already on.',
  ApiException(code: 'mfa_not_enabled') => 'Two-step verification is off.',
  ApiException(code: 'mfa_busy') => 'Something else changed your settings. Try again.',
  ApiException(code: 'account_locked') => 'Too many attempts. Try again later.',
  _ => describeError(error),
};

class _MfaSection extends ConsumerWidget {
  const _MfaSection();

  Future<void> _turnOn(BuildContext context, WidgetRef ref) async {
    final input = await askForCredentials(
      context,
      title: 'Set up an authenticator app',
      message: 'Enter your password to start.',
      action: 'Continue',
    );
    if (input == null || !context.mounted) return;
    final TotpSetup setup;
    try {
      setup = await ref.read(chabiAccountApiProvider)!.beginTotp(password: input.password);
    } on Object catch (e) {
      if (context.mounted) showMessage(context, describeSecurityError(e));
      return;
    }
    if (!context.mounted) return;
    await Navigator.of(context).push<void>(MaterialPageRoute(builder: (_) => TotpSetupScreen(setup: setup)));
    ref.invalidate(mfaStatusProvider);
  }

  Future<void> _newRecoveryCodes(BuildContext context, WidgetRef ref) async {
    final input = await askForCredentials(
      context,
      title: 'New recovery codes',
      message: 'Your old recovery codes stop working.',
      action: 'Create codes',
      needsCode: true,
    );
    if (input == null || !context.mounted) return;
    final List<String> codes;
    try {
      codes = await ref
          .read(chabiAccountApiProvider)!
          .regenerateRecoveryCodes(password: input.password, code: input.code!);
    } on Object catch (e) {
      if (context.mounted) showMessage(context, describeSecurityError(e));
      return;
    }
    if (!context.mounted) return;
    await Navigator.of(context).push<void>(MaterialPageRoute(builder: (_) => RecoveryCodesScreen(codes: codes)));
    ref.invalidate(mfaStatusProvider);
  }

  Future<void> _turnOff(BuildContext context, WidgetRef ref) async {
    final input = await askForCredentials(
      context,
      title: 'Turn off two-step verification?',
      message: 'Signing in will need only your password.',
      action: 'Turn off',
      needsCode: true,
    );
    if (input == null || !context.mounted) return;
    try {
      await ref.read(chabiAccountApiProvider)!.disableMfa(password: input.password, code: input.code!);
      if (context.mounted) showMessage(context, 'Two-step verification is off.');
    } on Object catch (e) {
      if (context.mounted) showMessage(context, describeSecurityError(e));
    }
    ref.invalidate(mfaStatusProvider);
  }

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final status = ref.watch(mfaStatusProvider);
    return switch (status) {
      AsyncData(value: MfaStatus(enabled: true, :final recoveryCodesLeft, :final enabledAt)) => Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          ListTile(
            key: const Key('mfaOn'),
            leading: Icon(Icons.verified_user_outlined, color: context.colors.line(TransitLine.moneyIn)),
            title: const Text('On: authenticator app'),
            subtitle: Text(
              [
                if (enabledAt != null) 'Since ${formatDateTime(enabledAt)}',
                '$recoveryCodesLeft recovery ${recoveryCodesLeft == 1 ? 'code' : 'codes'} left',
              ].join(' · '),
            ),
          ),
          OverflowBar(
            alignment: MainAxisAlignment.end,
            spacing: 8,
            children: [
              TextButton(
                key: const Key('newRecoveryCodes'),
                onPressed: () => _newRecoveryCodes(context, ref),
                child: const Text('New recovery codes'),
              ),
              TextButton(
                key: const Key('turnOffMfa'),
                onPressed: () => _turnOff(context, ref),
                style: TextButton.styleFrom(foregroundColor: context.colors.alertText),
                child: const Text('Turn off'),
              ),
              const SizedBox(width: 8),
            ],
          ),
        ],
      ),
      AsyncData() => ListTile(
        key: const Key('mfaOff'),
        leading: const Icon(Icons.shield_outlined),
        title: const Text('Off'),
        subtitle: const Text('Ask for a code from an authenticator app when signing in'),
        trailing: OutlinedButton(
          key: const Key('turnOnMfa'),
          onPressed: () => _turnOn(context, ref),
          child: const Text('Turn on'),
        ),
      ),
      AsyncError(:final error) => ListTile(
        leading: Icon(Icons.error_outline, color: context.colors.alertText),
        title: Text(describeSecurityError(error)),
        trailing: TextButton(onPressed: () => ref.invalidate(mfaStatusProvider), child: const Text('Retry')),
      ),
      _ => const Padding(padding: EdgeInsets.all(16), child: LinearProgressIndicator()),
    };
  }
}

class _AppLockTile extends ConsumerStatefulWidget {
  const _AppLockTile();

  @override
  ConsumerState<_AppLockTile> createState() => _AppLockTileState();
}

class _AppLockTileState extends ConsumerState<_AppLockTile> {
  bool _busy = false;

  Future<void> _toggle(bool on) async {
    setState(() => _busy = true);
    final lock = ref.read(appLockProvider.notifier);
    try {
      if (on) {
        final enabled = await lock.enable();
        if (!enabled && mounted) showMessage(context, 'The app lock stays off.');
      } else {
        await lock.disable();
      }
    } on DeviceAuthException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final enabled = ref.watch(appLockProvider).value?.enabled ?? false;
    final supported = ref.watch(deviceAuthSupportedProvider).value ?? false;
    final minutes = ref.watch(appConfigProvider).appLockAfter.inMinutes;
    return SwitchListTile(
      key: const Key('appLockSwitch'),
      secondary: Icon(Icons.fingerprint, color: context.colors.fg),
      title: const Text('App lock'),
      subtitle: Text(
        supported || enabled
            ? 'Ask for your fingerprint, face or screen lock when the app opens, and after '
                  '$minutes ${minutes == 1 ? 'minute' : 'minutes'} in the background'
            : 'Set a screen lock on this device to use it',
      ),
      value: enabled,
      onChanged: _busy || !(supported || enabled) ? null : _toggle,
    );
  }
}
