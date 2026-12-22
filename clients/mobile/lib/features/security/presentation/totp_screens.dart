import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:qr_flutter/qr_flutter.dart';

import '../../../app/providers.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/shell.dart';
import '../../../core/ui/theme.dart';
import '../../auth/domain/mfa.dart';
import 'security_screen.dart';

/// Asks for the password, and with [needsCode] also for a code (authenticator app or recovery code), before a
/// change to two-step verification. `null` when cancelled.
Future<({String password, String? code})?> askForCredentials(
  BuildContext context, {
  required String title,
  required String message,
  required String action,
  bool needsCode = false,
}) {
  return showDialog<({String password, String? code})>(
    context: context,
    builder: (context) => _CredentialsDialog(title: title, message: message, action: action, needsCode: needsCode),
  );
}

class _CredentialsDialog extends StatefulWidget {
  const _CredentialsDialog({required this.title, required this.message, required this.action, required this.needsCode});

  final String title;
  final String message;
  final String action;
  final bool needsCode;

  @override
  State<_CredentialsDialog> createState() => _CredentialsDialogState();
}

class _CredentialsDialogState extends State<_CredentialsDialog> {
  final _formKey = GlobalKey<FormState>();
  final _password = TextEditingController();
  final _code = TextEditingController();

  @override
  void dispose() {
    _password.dispose();
    _code.dispose();
    super.dispose();
  }

  void _submit() {
    if (!_formKey.currentState!.validate()) return;
    Navigator.of(context).pop((password: _password.text, code: widget.needsCode ? _code.text.trim() : null));
  }

  @override
  Widget build(BuildContext context) {
    return AlertDialog(
      title: Text(widget.title),
      content: Form(
        key: _formKey,
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Text(widget.message),
            const SizedBox(height: 12),
            TextFormField(
              key: const Key('confirmCurrentPassword'),
              controller: _password,
              decoration: const InputDecoration(labelText: 'Password'),
              obscureText: true,
              autofocus: true,
              autofillHints: const [AutofillHints.password],
              validator: (v) => v != null && v.isNotEmpty ? null : 'Enter your password.',
            ),
            if (widget.needsCode) ...[
              const SizedBox(height: 12),
              TextFormField(
                key: const Key('confirmMfaCode'),
                controller: _code,
                decoration: const InputDecoration(labelText: 'Code from the app, or a recovery code'),
                autocorrect: false,
                enableSuggestions: false,
                autofillHints: const [AutofillHints.oneTimeCode],
                onFieldSubmitted: (_) => _submit(),
                validator: (v) => v != null && v.trim().length >= 6 ? null : 'Enter the code.',
              ),
            ],
          ],
        ),
      ),
      actions: [
        TextButton(onPressed: () => Navigator.of(context).pop(), child: const Text('Cancel')),
        FilledButton(key: const Key('confirmCredentials'), onPressed: _submit, child: Text(widget.action)),
      ],
    );
  }
}

/// Shows the new authenticator secret (QR code for another device, the secret to copy into an app on this phone),
/// then turns MFA on with a code from the app and shows the recovery codes.
class TotpSetupScreen extends ConsumerStatefulWidget {
  const TotpSetupScreen({super.key, required this.setup});

  final TotpSetup setup;

  @override
  ConsumerState<TotpSetupScreen> createState() => _TotpSetupScreenState();
}

class _TotpSetupScreenState extends ConsumerState<TotpSetupScreen> {
  final _formKey = GlobalKey<FormState>();
  final _code = TextEditingController();
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _code.dispose();
    super.dispose();
  }

  Future<void> _confirm() async {
    if (!_formKey.currentState!.validate()) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final codes = await ref.read(chabiAccountApiProvider)!.confirmTotp(code: _code.text.trim());
      if (!mounted) return;
      await Navigator.of(
        context,
      ).pushReplacement(MaterialPageRoute<void>(builder: (_) => RecoveryCodesScreen(codes: codes, justEnabled: true)));
    } on Object catch (e) {
      if (mounted) setState(() => _error = describeSecurityError(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  /// `ABCD EFGH ...`: easier to read and type.
  static String _grouped(String secret) => RegExp('.{1,4}').allMatches(secret).map((m) => m.group(0)).join(' ');

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final setup = widget.setup;
    return WalletScaffold(
      appBar: WalletAppBar(title: const Text('Authenticator app')),
      body: ReadableWidth(
        maxWidth: maxFormWidth + 48,
        child: SafeArea(
          child: SingleChildScrollView(
            padding: const EdgeInsets.all(24),
            child: Form(
              key: _formKey,
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  const Text(
                    '1. Scan this code with an authenticator app on another device, or copy the key below into an '
                    'app on this phone.',
                  ),
                  const SizedBox(height: 16),
                  Center(
                    child: Container(
                      key: const Key('totpQr'),
                      // Dark modules on white in both themes: scanners read an inverted code badly.
                      decoration: BoxDecoration(
                        color: WalletColors.light.card,
                        borderRadius: WalletRadii.controlBorder,
                        border: Border.all(color: context.colors.rule),
                      ),
                      padding: const EdgeInsets.all(14),
                      child: QrImageView(
                        data: setup.otpauthUri,
                        size: 200,
                        backgroundColor: WalletColors.light.card,
                        semanticsLabel: 'QR code for your authenticator app',
                        eyeStyle: QrEyeStyle(eyeShape: QrEyeShape.square, color: WalletColors.light.fg),
                        dataModuleStyle: QrDataModuleStyle(
                          dataModuleShape: QrDataModuleShape.square,
                          color: WalletColors.light.fg,
                        ),
                      ),
                    ),
                  ),
                  const SizedBox(height: 16),
                  Text('Setup key', style: WalletText.label),
                  Row(
                    children: [
                      Expanded(
                        child: SelectableText(
                          _grouped(setup.secret),
                          key: const Key('totpSecret'),
                          style: WalletText.mono.copyWith(fontSize: 17, color: context.colors.fg),
                        ),
                      ),
                      IconButton(
                        key: const Key('copySecret'),
                        tooltip: 'Copy key',
                        icon: const Icon(Icons.copy),
                        onPressed: () async {
                          await Clipboard.setData(ClipboardData(text: setup.secret));
                          if (context.mounted) {
                            showMessage(context, 'Key copied. Paste it into your authenticator app.');
                          }
                        },
                      ),
                    ],
                  ),
                  const SizedBox(height: 4),
                  Text(
                    'Time-based, 6 digits. Finish within ${setup.expiresIn.inMinutes} minutes.',
                    style: theme.textTheme.bodySmall,
                  ),
                  const SizedBox(height: 24),
                  const Text('2. Enter the 6-digit code the app shows.'),
                  const SizedBox(height: 8),
                  TextFormField(
                    key: const Key('totpCode'),
                    controller: _code,
                    decoration: const InputDecoration(labelText: 'Code'),
                    keyboardType: TextInputType.number,
                    autofillHints: const [AutofillHints.oneTimeCode],
                    onFieldSubmitted: (_) => _confirm(),
                    validator: (v) => v != null && RegExp(r'^\d{6}$').hasMatch(v.trim()) ? null : 'Enter the 6 digits.',
                  ),
                  if (_error != null) ...[const SizedBox(height: 12), FormError(_error!)],
                  const SizedBox(height: 24),
                  FilledButton(
                    key: const Key('confirmTotp'),
                    onPressed: _busy ? null : _confirm,
                    child: const Text('Turn on'),
                  ),
                ],
              ),
            ),
          ),
        ),
      ),
    );
  }
}

/// The ten recovery codes, shown once (Chabi keeps only their hashes). Each signs in once in place of a code.
class RecoveryCodesScreen extends StatelessWidget {
  const RecoveryCodesScreen({super.key, required this.codes, this.justEnabled = false});

  final List<String> codes;
  final bool justEnabled;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return WalletScaffold(
      appBar: WalletAppBar(title: const Text('Recovery codes')),
      body: ReadableWidth(
        maxWidth: maxFormWidth + 48,
        child: SafeArea(
          child: ListView(
            padding: const EdgeInsets.all(24),
            children: [
              if (justEnabled) ...[
                Text('Two-step verification is on.', style: theme.textTheme.titleMedium),
                const SizedBox(height: 8),
              ],
              const Text(
                'Keep these codes somewhere safe. Each one signs you in once if you lose your authenticator app. '
                'They are shown only now.',
              ),
              const SizedBox(height: 16),
              Panel(
                child: SelectableText(
                  codes.join('\n'),
                  key: const Key('recoveryCodes'),
                  style: WalletText.mono.copyWith(fontSize: 16, height: 1.7, color: context.colors.fg),
                ),
              ),
              const SizedBox(height: 8),
              OutlinedButton.icon(
                key: const Key('copyRecoveryCodes'),
                icon: const Icon(Icons.copy),
                label: const Text('Copy all'),
                onPressed: () async {
                  await Clipboard.setData(ClipboardData(text: codes.join('\n')));
                  if (context.mounted) showMessage(context, 'Recovery codes copied.');
                },
              ),
              const SizedBox(height: 8),
              FilledButton(
                key: const Key('recoveryCodesDone'),
                onPressed: () => Navigator.of(context).pop(),
                child: const Text('I saved them'),
              ),
            ],
          ),
        ),
      ),
    );
  }
}
