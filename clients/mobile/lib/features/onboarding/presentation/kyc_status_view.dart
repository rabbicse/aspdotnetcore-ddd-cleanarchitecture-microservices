import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/ui/common_widgets.dart';
import '../application/onboarding_providers.dart';
import '../domain/customer.dart';

/// Follows the customer's KYC status and shows [verified] once they pass.
class KycStatusView extends ConsumerWidget {
  const KycStatusView({super.key, required this.customerId, required this.verified});

  final String customerId;
  final WidgetBuilder verified;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final customer = ref.watch(customerProvider(customerId));
    // Polling carries on after a failed request, so the last answer wins over a passing error.
    if (!customer.hasValue) {
      return customer.hasError
          ? ErrorView(error: customer.error!, onRetry: () => ref.invalidate(customerProvider(customerId)))
          : const Center(child: CircularProgressIndicator());
    }
    return switch (customer.value) {
      null => const _Padded(
        WaitingView(title: 'Setting up your profile', message: 'Your registration has been received.'),
      ),
      final c when c.status == KycStatus.verified => verified(context),
      final c when c.status == KycStatus.rejected => _Padded(_RejectedCard(customer: c)),
      final c => _Padded(
        WaitingView(
          icon: Icons.verified_user_outlined,
          title: 'Checking your details',
          message: 'Hi ${c.firstName}, we are verifying who you are. Add your documents in the meantime.',
        ),
      ),
    };
  }
}

class _Padded extends StatelessWidget {
  const _Padded(this.child);

  final Widget child;

  @override
  Widget build(BuildContext context) => ListView(padding: const EdgeInsets.all(16), children: [child]);
}

class _RejectedCard extends StatelessWidget {
  const _RejectedCard({required this.customer});

  final Customer customer;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Card(
      color: theme.colorScheme.errorContainer,
      child: Padding(
        padding: const EdgeInsets.all(20),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text('We could not verify you', style: theme.textTheme.titleMedium),
            const SizedBox(height: 8),
            Text(customer.rejectionReason ?? 'Your application was not approved.'),
          ],
        ),
      ),
    );
  }
}
