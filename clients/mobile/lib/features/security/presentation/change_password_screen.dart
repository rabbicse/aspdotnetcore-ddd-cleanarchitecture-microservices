import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/shell.dart';
import '../../auth/presentation/forgot_password_screen.dart';
import 'security_screen.dart';

/// Changes the password (`POST /api/v1/users/me/password`). Chabi signs out the user's other sessions; this one
/// stays. Pops with `true` on success.
class ChangePasswordScreen extends ConsumerStatefulWidget {
  const ChangePasswordScreen({super.key});

  @override
  ConsumerState<ChangePasswordScreen> createState() => _ChangePasswordScreenState();
}

class _ChangePasswordScreenState extends ConsumerState<ChangePasswordScreen> {
  final _formKey = GlobalKey<FormState>();
  final _current = TextEditingController();
  final _password = TextEditingController();
  final _confirm = TextEditingController();
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _current.dispose();
    _password.dispose();
    _confirm.dispose();
    super.dispose();
  }

  Future<void> _change() async {
    if (!_formKey.currentState!.validate()) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref
          .read(chabiAccountApiProvider)!
          .changePassword(currentPassword: _current.text, newPassword: _password.text);
      if (mounted) Navigator.of(context).pop(true);
    } on Object catch (e) {
      if (mounted) setState(() => _error = describeSecurityError(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return WalletScaffold(
      appBar: WalletAppBar(title: const Text('Change password')),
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
                    'Your other devices are signed out; this one stays signed in.',
                    style: theme.textTheme.bodyLarge,
                  ),
                  const SizedBox(height: 20),
                  TextFormField(
                    key: const Key('currentPassword'),
                    controller: _current,
                    decoration: const InputDecoration(labelText: 'Current password'),
                    obscureText: true,
                    autofillHints: const [AutofillHints.password],
                    validator: (v) => v != null && v.isNotEmpty ? null : 'Enter your current password.',
                  ),
                  const SizedBox(height: 12),
                  NewPasswordFields(password: _password, confirm: _confirm),
                  if (_error != null) ...[const SizedBox(height: 12), FormError(_error!)],
                  const SizedBox(height: 24),
                  FilledButton(
                    key: const Key('savePassword'),
                    onPressed: _busy ? null : _change,
                    child: const Text('Change password'),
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
