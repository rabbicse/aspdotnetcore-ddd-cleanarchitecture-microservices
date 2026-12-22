import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/developer_panel.dart';
import '../../../core/http/api_exception.dart';
import '../../../core/saga/saga.dart';
import '../../../core/ui/brand.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/money_widgets.dart';
import '../../../core/ui/saga_line.dart';
import '../../../core/ui/shell.dart';
import '../../../core/ui/theme.dart';
import '../../appearance/presentation/theme_button.dart';
import '../application/onboarding_providers.dart';
import '../domain/customer.dart';
import '../domain/kyc_saga.dart';

/// Onboarding step one: register as a KYC customer.
class RegisterCustomerScreen extends ConsumerStatefulWidget {
  const RegisterCustomerScreen({super.key, this.onSignOut});

  final VoidCallback? onSignOut;

  @override
  ConsumerState<RegisterCustomerScreen> createState() => _RegisterCustomerScreenState();
}

class _RegisterCustomerScreenState extends ConsumerState<RegisterCustomerScreen> {
  final _formKey = GlobalKey<FormState>();
  final _firstName = TextEditingController();
  final _lastName = TextEditingController();
  final _city = TextEditingController();
  final _country = TextEditingController();
  DateTime? _dob;
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    for (final c in [_firstName, _lastName, _city, _country]) {
      c.dispose();
    }
    super.dispose();
  }

  Future<void> _pickDob() async {
    final now = DateTime.now();
    final picked = await showDatePicker(
      context: context,
      initialDate: _dob ?? DateTime(now.year - 25),
      firstDate: DateTime(1900),
      lastDate: now,
      helpText: 'Date of birth',
    );
    if (picked != null) setState(() => _dob = picked);
  }

  Future<void> _submit() async {
    final valid = _formKey.currentState!.validate();
    if (_dob == null) setState(() => _error = 'Choose your date of birth.');
    if (!valid || _dob == null) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref
          .read(customerIdProvider.notifier)
          .register(
            NewCustomer(
              firstName: _firstName.text.trim(),
              lastName: _lastName.text.trim(),
              dateOfBirth: _dob!,
              city: _city.text.trim(),
              country: _country.text.trim(),
            ),
          );
    } on Object catch (e) {
      if (mounted) setState(() => _error = describeError(e));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  String? _required(String? value) {
    final text = value?.trim() ?? '';
    if (text.isEmpty) return 'Required.';
    if (text.length > 100) return 'At most 100 characters.';
    return null;
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final dob = _dob;
    final colors = context.colors;
    return WalletScaffold(
      appBar: WalletAppBar(
        title: const Wordmark(),
        actions: [
          const ThemeButton(),
          const DeveloperButton(),
          if (widget.onSignOut != null)
            IconButton(tooltip: 'Sign out', icon: const Icon(Icons.logout), onPressed: widget.onSignOut),
        ],
      ),
      body: Form(
        key: _formKey,
        child: Column(
          children: [
            Expanded(
              child: BandedScroll(
                maxWidth: maxFormWidth,
                header: const BandHeading(
                  'Open your wallet',
                  subtitle:
                      'Tell us who you are. We check your details before your wallet opens; it usually takes a few '
                      'seconds.',
                ),
                lead: MoneyCard(
                  line: TransitLine.identity,
                  top: Text(
                    'KYC route',
                    style: theme.textTheme.titleMedium?.copyWith(color: colors.tile(TransitLine.identity).ink),
                  ),
                  child: const SagaLine(saga: plannedKyc),
                ),
                children: [
                  const SizedBox(height: 16),
                  Panel(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: [
                        TextFormField(
                          key: const Key('firstName'),
                          controller: _firstName,
                          decoration: const InputDecoration(labelText: 'First name'),
                          textCapitalization: TextCapitalization.words,
                          textInputAction: TextInputAction.next,
                          validator: _required,
                        ),
                        const SizedBox(height: 16),
                        TextFormField(
                          key: const Key('lastName'),
                          controller: _lastName,
                          decoration: const InputDecoration(labelText: 'Last name'),
                          textCapitalization: TextCapitalization.words,
                          textInputAction: TextInputAction.next,
                          validator: _required,
                        ),
                        const SizedBox(height: 16),
                        Material(
                          color: colors.field,
                          shape: RoundedRectangleBorder(
                            borderRadius: WalletRadii.controlBorder,
                            side: BorderSide(color: colors.control, width: 1.25),
                          ),
                          clipBehavior: Clip.antiAlias,
                          child: ListTile(
                            key: const Key('dob'),
                            leading: const Icon(Icons.cake_outlined),
                            title: const Text('Date of birth'),
                            subtitle: Text(
                              dob == null
                                  ? 'Not set'
                                  : '${dob.day.toString().padLeft(2, '0')}/${dob.month.toString().padLeft(2, '0')}/${dob.year}',
                              style: theme.textTheme.bodyLarge?.copyWith(color: dob == null ? colors.muted : colors.fg),
                            ),
                            trailing: Icon(Icons.edit_calendar_outlined, color: colors.fg),
                            onTap: _pickDob,
                          ),
                        ),
                        const SizedBox(height: 16),
                        TextFormField(
                          controller: _city,
                          decoration: const InputDecoration(labelText: 'City (optional)'),
                          textCapitalization: TextCapitalization.words,
                          textInputAction: TextInputAction.next,
                        ),
                        const SizedBox(height: 16),
                        TextFormField(
                          controller: _country,
                          decoration: const InputDecoration(labelText: 'Country (optional)'),
                          textCapitalization: TextCapitalization.words,
                        ),
                      ],
                    ),
                  ),
                ],
              ),
            ),
            // The action stays in reach above the keyboard: a footer, not the end of a long form.
            Material(
              color: colors.bar,
              shape: Border(top: BorderSide(color: colors.rule)),
              child: SafeArea(
                top: false,
                child: ReadableWidth(
                  maxWidth: maxFormWidth + 40,
                  child: Padding(
                    padding: const EdgeInsets.fromLTRB(20, 12, 20, 16),
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: [
                        if (_error != null) ...[FormError(_error!), const SizedBox(height: 12)],
                        FilledButton(
                          key: const Key('register'),
                          onPressed: _busy ? null : _submit,
                          child: _busy ? const ButtonSpinner() : const Text('Register'),
                        ),
                      ],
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
