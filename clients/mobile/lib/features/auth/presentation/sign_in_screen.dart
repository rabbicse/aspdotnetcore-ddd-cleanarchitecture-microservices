import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/developer_panel.dart';
import '../../../core/http/api_exception.dart';
import '../../../core/ui/brand.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/theme.dart';
import '../application/auth_controller.dart';
import '../domain/mfa.dart';
import 'forgot_password_screen.dart';

/// Email and password sign-in (or account creation) against Chabi; for an account with MFA, a second step asks for
/// a code from the authenticator app or a recovery code.
class SignInScreen extends ConsumerStatefulWidget {
  const SignInScreen({super.key});

  @override
  ConsumerState<SignInScreen> createState() => _SignInScreenState();
}

class _SignInScreenState extends ConsumerState<SignInScreen> {
  final _formKey = GlobalKey<FormState>();
  final _email = TextEditingController();
  final _password = TextEditingController();
  final _name = TextEditingController();
  final _code = TextEditingController();
  MfaChallenge? _challenge;
  bool _rememberDevice = false;
  bool _creatingAccount = false;
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _email.dispose();
    _password.dispose();
    _name.dispose();
    _code.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    if (!_formKey.currentState!.validate()) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    final auth = ref.read(authControllerProvider.notifier);
    try {
      if (_creatingAccount) {
        await auth.register(_email.text.trim(), _password.text, name: _name.text.trim());
      } else {
        await auth.signIn(_email.text.trim(), _password.text);
      }
    } on MfaChallenge catch (challenge) {
      if (mounted) {
        setState(() {
          _challenge = challenge;
          _code.clear();
          _rememberDevice = false;
        });
      }
    } on Object catch (e) {
      if (mounted) setState(() => _error = _describe(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _verify() async {
    final challenge = _challenge;
    if (challenge == null || !_formKey.currentState!.validate()) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref
          .read(authControllerProvider.notifier)
          .completeMfa(challenge, _code.text, rememberDevice: _rememberDevice);
    } on ApiException catch (e) {
      if (!mounted) return;
      setState(() {
        if (e.code == 'invalid_mfa_token') {
          // The 5-minute challenge ran out (or cannot be used): back to the password.
          _challenge = null;
          _password.clear();
          _error = 'That took too long. Enter your password again.';
        } else {
          _error = _describe(e);
        }
      });
    } on Object catch (e) {
      if (mounted) setState(() => _error = _describe(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  void _backToPassword() => setState(() {
    _challenge = null;
    _error = null;
  });

  String _describe(Object error) => switch (error) {
    ApiException(code: 'invalid_credentials') => 'Wrong email or password.',
    ApiException(code: 'email_taken') => 'An account with this email already exists. Sign in instead.',
    ApiException(code: 'account_locked') => 'Too many attempts. Try again later.',
    ApiException(code: 'invalid_mfa_code') => 'That code is wrong or was already used.',
    _ => describeError(error),
  };

  Future<void> _forgotPassword() async {
    final message = await Navigator.of(
      context,
    ).push<String>(MaterialPageRoute(builder: (_) => ForgotPasswordScreen(initialEmail: _email.text.trim())));
    if (message != null && mounted) {
      setState(() {
        _error = null;
        _password.clear();
      });
      ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(message)));
    }
  }

  List<Widget> _codeStep(ThemeData theme) => [
    Semantics(header: true, child: Text('Two-step verification', style: theme.textTheme.headlineSmall)),
    const SizedBox(height: 8),
    Text(
      'Enter the 6-digit code from your authenticator app, or one of your recovery codes.',
      style: theme.textTheme.bodyMedium,
    ),
    const SizedBox(height: 20),
    TextFormField(
      key: const Key('mfaCode'),
      controller: _code,
      decoration: const InputDecoration(labelText: 'Code'),
      style: theme.textTheme.headlineSmall?.copyWith(
        fontFamily: TransitFonts.mono,
        fontFeatures: TransitFonts.monoFeatures,
        letterSpacing: 4,
      ),
      autofocus: true,
      autocorrect: false,
      enableSuggestions: false,
      autofillHints: const [AutofillHints.oneTimeCode],
      textInputAction: TextInputAction.done,
      onFieldSubmitted: (_) => _verify(),
      validator: (v) => v != null && v.trim().length >= 6 ? null : 'Enter the code.',
    ),
    const SizedBox(height: 8),
    CheckboxListTile(
      key: const Key('rememberDevice'),
      value: _rememberDevice,
      onChanged: _busy ? null : (value) => setState(() => _rememberDevice = value ?? false),
      title: const Text('Remember this device'),
      subtitle: const Text('Skip this step when you sign in on this phone for a while.'),
      controlAffinity: ListTileControlAffinity.leading,
      contentPadding: EdgeInsets.zero,
    ),
  ];

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final roomy = MediaQuery.sizeOf(context).height >= 720;
    return Scaffold(
      body: SafeArea(
        child: Column(
          children: [
            const Align(
              alignment: Alignment.centerRight,
              child: Padding(padding: EdgeInsets.all(4), child: DeveloperButton()),
            ),
            Expanded(
              child: Center(
                child: SingleChildScrollView(
                  padding: const EdgeInsets.fromLTRB(24, 0, 24, 24),
                  child: ConstrainedBox(
                    constraints: const BoxConstraints(maxWidth: 480),
                    child: Form(
                      key: _formKey,
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.stretch,
                        children: [
                          const Center(child: Wordmark(large: true)),
                          // On a short screen the form comes first: the map and the tagline step aside.
                          if (roomy) ...[
                            const SizedBox(height: 20),
                            const NetworkMap(height: 128),
                            const SizedBox(height: 12),
                            Text(
                              'Top up, send and withdraw, and follow every step to its terminus.',
                              textAlign: TextAlign.center,
                              style: theme.textTheme.bodyMedium,
                            ),
                          ],
                          const SizedBox(height: 28),
                          if (_challenge != null)
                            ..._codeStep(theme)
                          else ...[
                            SegmentedButton<bool>(
                              showSelectedIcon: false,
                              segments: const [
                                ButtonSegment(value: false, label: Text('Sign in')),
                                ButtonSegment(value: true, label: Text('Create account')),
                              ],
                              selected: {_creatingAccount},
                              onSelectionChanged: (selection) => setState(() => _creatingAccount = selection.first),
                            ),
                            const SizedBox(height: 20),
                            if (_creatingAccount) ...[
                              TextFormField(
                                controller: _name,
                                decoration: const InputDecoration(labelText: 'Name (optional)'),
                                textInputAction: TextInputAction.next,
                              ),
                              const SizedBox(height: 14),
                            ],
                            TextFormField(
                              key: const Key('email'),
                              controller: _email,
                              decoration: const InputDecoration(labelText: 'Email'),
                              keyboardType: TextInputType.emailAddress,
                              autofillHints: const [AutofillHints.email],
                              textInputAction: TextInputAction.next,
                              validator: (v) => v != null && v.contains('@') ? null : 'Enter your email address.',
                            ),
                            const SizedBox(height: 14),
                            TextFormField(
                              key: const Key('password'),
                              controller: _password,
                              decoration: const InputDecoration(labelText: 'Password'),
                              obscureText: true,
                              autofillHints: const [AutofillHints.password],
                              onFieldSubmitted: (_) => _submit(),
                              validator: (v) => v != null && v.length >= 8 ? null : 'At least 8 characters.',
                            ),
                            if (!_creatingAccount)
                              Align(
                                alignment: Alignment.centerRight,
                                child: TextButton(
                                  key: const Key('forgotPassword'),
                                  onPressed: _busy ? null : _forgotPassword,
                                  child: const Text('Forgot password?'),
                                ),
                              ),
                          ],
                          if (_error != null) ...[const SizedBox(height: 12), FormError(_error!)],
                          const SizedBox(height: 20),
                          FilledButton(
                            key: const Key('submit'),
                            onPressed: _busy ? null : (_challenge != null ? _verify : _submit),
                            child: _busy
                                ? const ButtonSpinner()
                                : Text(
                                    _challenge != null ? 'Verify' : (_creatingAccount ? 'Create account' : 'Sign in'),
                                  ),
                          ),
                          if (_challenge != null) ...[
                            const SizedBox(height: 8),
                            TextButton(onPressed: _busy ? null : _backToPassword, child: const Text('Back')),
                          ],
                        ],
                      ),
                    ),
                  ),
                ),
              ),
            ),
          ],
        ),
      ),
    );
  }
}
