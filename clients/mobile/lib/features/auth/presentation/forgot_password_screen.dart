import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../../core/http/api_exception.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/shell.dart';
import '../../../core/ui/theme.dart';

/// Step one of a password reset: Chabi emails a reset token. Pops with a message for the sign-in screen once the
/// password has been reset ([ResetPasswordScreen]).
class ForgotPasswordScreen extends ConsumerStatefulWidget {
  const ForgotPasswordScreen({super.key, this.initialEmail = ''});

  final String initialEmail;

  @override
  ConsumerState<ForgotPasswordScreen> createState() => _ForgotPasswordScreenState();
}

class _ForgotPasswordScreenState extends ConsumerState<ForgotPasswordScreen> {
  final _formKey = GlobalKey<FormState>();
  late final _email = TextEditingController(text: widget.initialEmail);
  bool _busy = false;
  bool _sent = false;
  String? _error;

  @override
  void dispose() {
    _email.dispose();
    super.dispose();
  }

  Future<void> _send() async {
    if (!_formKey.currentState!.validate()) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref.read(authRepositoryProvider)!.forgotPassword(_email.text);
      if (mounted) setState(() => _sent = true);
    } on Object catch (e) {
      if (mounted) setState(() => _error = describeError(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _enterToken() async {
    final message = await Navigator.of(
      context,
    ).push<String>(MaterialPageRoute(builder: (_) => const ResetPasswordScreen()));
    if (message != null && mounted) Navigator.of(context).pop(message);
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return WalletScaffold(
      appBar: WalletAppBar(title: const Text('Reset password')),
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
                  Text('We email you a reset token. It works once, for one hour.', style: theme.textTheme.bodyLarge),
                  const SizedBox(height: 16),
                  TextFormField(
                    key: const Key('resetEmail'),
                    controller: _email,
                    decoration: const InputDecoration(labelText: 'Email'),
                    keyboardType: TextInputType.emailAddress,
                    autofillHints: const [AutofillHints.email],
                    validator: (v) => v != null && v.contains('@') ? null : 'Enter your email address.',
                  ),
                  if (_sent) ...[
                    const SizedBox(height: 12),
                    Text(
                      'If an account uses this address, a reset token is on its way. Check your email.',
                      key: const Key('resetSent'),
                      style: TextStyle(color: theme.colorScheme.primary),
                    ),
                  ],
                  if (_error != null) ...[const SizedBox(height: 12), FormError(_error!)],
                  const SizedBox(height: 24),
                  FilledButton(
                    key: const Key('sendReset'),
                    onPressed: _busy ? null : _send,
                    child: Text(_sent ? 'Send again' : 'Send reset email'),
                  ),
                  const SizedBox(height: 8),
                  OutlinedButton(
                    key: const Key('haveToken'),
                    onPressed: _busy ? null : _enterToken,
                    child: const Text('I have a reset token'),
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

/// Step two: the token from the email (pasted as it is, or the whole link) and the new password. Pops with a
/// message on success.
class ResetPasswordScreen extends ConsumerStatefulWidget {
  const ResetPasswordScreen({super.key});

  @override
  ConsumerState<ResetPasswordScreen> createState() => _ResetPasswordScreenState();
}

class _ResetPasswordScreenState extends ConsumerState<ResetPasswordScreen> {
  final _formKey = GlobalKey<FormState>();
  final _token = TextEditingController();
  final _password = TextEditingController();
  final _confirm = TextEditingController();
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _token.dispose();
    _password.dispose();
    _confirm.dispose();
    super.dispose();
  }

  Future<void> _reset() async {
    if (!_formKey.currentState!.validate()) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref.read(authRepositoryProvider)!.resetPassword(_token.text, _password.text);
      if (mounted) Navigator.of(context).pop('Password changed. Sign in with your new password.');
    } on Object catch (e) {
      if (mounted) {
        setState(
          () => _error = switch (e) {
            ApiException(code: 'invalid_verification_token') =>
              'This reset token is wrong, expired or was already used. Ask for a new one.',
            _ => describeError(e),
          },
        );
      }
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return WalletScaffold(
      appBar: WalletAppBar(title: const Text('New password')),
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
                  Text(
                    'Paste the reset token from the email (or the whole link), then choose a new password.',
                    style: theme.textTheme.bodyLarge,
                  ),
                  const SizedBox(height: 16),
                  TextFormField(
                    key: const Key('resetToken'),
                    controller: _token,
                    decoration: const InputDecoration(labelText: 'Reset token', hintText: 'chp_…'),
                    style: const TextStyle(fontFamily: WalletFonts.mono, fontFeatures: WalletFonts.monoFeatures),
                    autocorrect: false,
                    enableSuggestions: false,
                    validator: (v) => v != null && v.trim().isNotEmpty ? null : 'Paste the token from the email.',
                  ),
                  const SizedBox(height: 12),
                  NewPasswordFields(password: _password, confirm: _confirm),
                  if (_error != null) ...[const SizedBox(height: 12), FormError(_error!)],
                  const SizedBox(height: 24),
                  FilledButton(
                    key: const Key('resetPassword'),
                    onPressed: _busy ? null : _reset,
                    child: const Text('Set new password'),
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

/// A new password typed twice (Chabi's rule: 8 characters or more; it also refuses common passwords).
class NewPasswordFields extends StatelessWidget {
  const NewPasswordFields({super.key, required this.password, required this.confirm});

  final TextEditingController password;
  final TextEditingController confirm;

  @override
  Widget build(BuildContext context) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        TextFormField(
          key: const Key('newPassword'),
          controller: password,
          decoration: const InputDecoration(labelText: 'New password'),
          obscureText: true,
          autofillHints: const [AutofillHints.newPassword],
          validator: (v) => v != null && v.length >= 8 ? null : 'At least 8 characters.',
        ),
        const SizedBox(height: 12),
        TextFormField(
          key: const Key('confirmPassword'),
          controller: confirm,
          decoration: const InputDecoration(labelText: 'New password again'),
          obscureText: true,
          validator: (v) => v == password.text ? null : 'The passwords do not match.',
        ),
      ],
    );
  }
}
