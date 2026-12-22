import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/saga/saga.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/money_widgets.dart';
import '../../../core/ui/saga_line.dart';
import '../../../core/ui/shell.dart';
import '../../../core/ui/theme.dart';
import '../application/onboarding_providers.dart';
import '../domain/customer.dart';
import '../domain/kyc_saga.dart';

/// Follows the customer's KYC status on the identity line and shows [verified] once they pass.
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
      null => _Padded(
        WaitingView(
          icon: Icons.how_to_reg_outlined,
          title: 'Setting up your profile',
          message: 'Your registration has been received. KYC records it in a moment.',
          child: SagaLine(saga: kycSaga(null)),
        ),
      ),
      final c when c.status == KycStatus.verified => verified(context),
      final c when c.status == KycStatus.rejected => _Padded(KycRejectedPanel(customer: c)),
      final c => _Padded(
        WaitingView(
          icon: Icons.verified_user_outlined,
          title: 'Checking your details',
          message: 'Hi ${c.firstName}, we are verifying who you are. Add your documents in the meantime.',
          child: SagaLine(saga: kycSaga(c)),
        ),
      ),
    };
  }
}

class _Padded extends StatelessWidget {
  const _Padded(this.child);

  final Widget child;

  @override
  Widget build(BuildContext context) => BandedScroll(header: const BandHeading('Your wallet'), lead: child);
}

/// The identity line suspended at Rejected, with the reason as a service alert.
class KycRejectedPanel extends StatelessWidget {
  const KycRejectedPanel({super.key, required this.customer});

  final Customer customer;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final reason = customer.rejectionReason;
    return MoneyCard(
      line: TransitLine.identity,
      alert: true,
      top: Semantics(
        header: true,
        child: Text(
          'We could not verify you',
          style: theme.textTheme.titleLarge?.copyWith(color: context.colors.alertText),
        ),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          SagaLine(saga: kycSaga(customer)),
          const SizedBox(height: 16),
          ServiceAlert(
            title: 'Suspended at screening',
            children: [
              if (reason != null)
                Text(reason, style: WalletText.mono.copyWith(color: context.colors.fg, fontSize: 14))
              else
                Text('Your application was not approved.', style: theme.textTheme.bodyMedium),
            ],
          ),
          const SizedBox(height: 14),
          Text('Your wallet does not open while the application is rejected.', style: theme.textTheme.bodyMedium),
        ],
      ),
    );
  }
}

/// The identity line in a small panel, for the Identity tab.
class KycLinePanel extends ConsumerWidget {
  const KycLinePanel({super.key, required this.customerId});

  final String customerId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final theme = Theme.of(context);
    final customer = ref.watch(customerProvider(customerId)).value;
    final saga = kycSaga(customer);
    final (title, detail, tone) = switch (saga.outcome) {
      SagaOutcome.arrived => ('Verified', 'KYC verified who you are. Your wallet is open.', PillTone.done),
      SagaOutcome.suspended => (
        'Rejected',
        customer?.rejectionReason ?? 'Your application was not approved.',
        PillTone.alert,
      ),
      SagaOutcome.moving when customer == null => (
        'Registered',
        'KYC is recording your registration.',
        PillTone.waiting,
      ),
      SagaOutcome.moving => ('Screening', 'Your name is being screened. This takes a few seconds.', PillTone.waiting),
    };
    return Panel(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Wrap(
            spacing: 12,
            runSpacing: 8,
            alignment: WrapAlignment.spaceBetween,
            crossAxisAlignment: WrapCrossAlignment.center,
            children: [
              const LineChip(line: TransitLine.identity, label: 'KYC'),
              StatusPill(title, tone: tone),
            ],
          ),
          const SizedBox(height: 16),
          SagaLine(saga: saga),
          const SizedBox(height: 12),
          Text(detail, style: theme.textTheme.bodyMedium),
        ],
      ),
    );
  }
}
