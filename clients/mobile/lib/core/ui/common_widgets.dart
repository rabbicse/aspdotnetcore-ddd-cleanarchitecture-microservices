import 'package:flutter/material.dart';

import '../http/api_exception.dart';
import '../saga/saga.dart';
import 'money_widgets.dart';
import 'theme.dart';

/// An error message with an optional retry button.
class ErrorView extends StatelessWidget {
  const ErrorView({super.key, required this.error, this.onRetry});

  final Object error;
  final VoidCallback? onRetry;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Center(
      child: Padding(
        padding: const EdgeInsets.all(24),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Icon(Icons.cloud_off_outlined, size: 40, color: context.colors.alertText),
            const SizedBox(height: 12),
            Text(describeError(error), textAlign: TextAlign.center, style: theme.textTheme.bodyLarge),
            if (onRetry != null) ...[
              const SizedBox(height: 16),
              OutlinedButton(onPressed: onRetry, child: const Text('Try again')),
            ],
          ],
        ),
      ),
    );
  }
}

/// Shown while the app waits for something that happens asynchronously on the server.
class WaitingView extends StatelessWidget {
  const WaitingView({
    super.key,
    required this.title,
    required this.message,
    this.icon = Icons.hourglass_top,
    this.line = TransitLine.identity,
    this.child,
  });

  final String title;
  final String message;
  final IconData icon;
  final TransitLine line;

  /// Shown under the message instead of the progress bar (e.g. a saga line).
  final Widget? child;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return MoneyCard(
      line: line,
      icon: icon,
      top: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(title, style: theme.textTheme.titleLarge?.copyWith(color: DefaultTextStyle.of(context).style.color)),
          const SizedBox(height: 4),
          Text(message),
        ],
      ),
      child: child ?? const LinearProgressIndicator(),
    );
  }
}

/// A card on the page. Never nested.
class Panel extends StatelessWidget {
  const Panel({super.key, required this.child, this.padding = const EdgeInsets.all(20), this.outline});

  final Widget child;
  final EdgeInsetsGeometry padding;

  /// An edge, only for what stopped (the alert colour).
  final Color? outline;

  @override
  Widget build(BuildContext context) {
    final colors = context.colors;
    return DecoratedBox(
      decoration: BoxDecoration(borderRadius: WalletRadii.cardBorder, boxShadow: cardShadow(colors)),
      child: Material(
        color: colors.card,
        clipBehavior: Clip.antiAlias,
        shape: RoundedRectangleBorder(
          borderRadius: WalletRadii.cardBorder,
          side: outline == null ? BorderSide.none : BorderSide(color: outline!, width: 1.5),
        ),
        child: Padding(padding: padding, child: child),
      ),
    );
  }
}

/// The soft shadow under a card.
List<BoxShadow> cardShadow(WalletColors colors) => [
  BoxShadow(color: colors.shadow, blurRadius: 20, offset: const Offset(0, 8)),
];

/// Why something was rejected, declined or failed: the alert colours, and the reason in words.
class ServiceAlert extends StatelessWidget {
  const ServiceAlert({super.key, required this.title, required this.children});

  final String title;
  final List<Widget> children;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final colors = context.colors;
    return Semantics(
      container: true,
      liveRegion: true,
      child: DecoratedBox(
        decoration: BoxDecoration(
          color: colors.alertGround,
          borderRadius: WalletRadii.controlBorder,
          border: Border.all(color: colors.alert),
        ),
        child: Padding(
          padding: const EdgeInsets.fromLTRB(14, 12, 14, 14),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Padding(
                padding: const EdgeInsets.only(top: 1),
                child: Icon(Icons.error_outline, color: colors.alertText, size: 20),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(title, style: theme.textTheme.titleSmall?.copyWith(color: colors.alertText)),
                    const SizedBox(height: 4),
                    ...children,
                  ],
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

/// A section title on the page, above a card or a list.
class SectionTitle extends StatelessWidget {
  const SectionTitle(this.text, {super.key, this.padding = const EdgeInsets.fromLTRB(4, 26, 4, 10)});

  final String text;
  final EdgeInsetsGeometry padding;

  @override
  Widget build(BuildContext context) => Padding(
    padding: padding,
    child: Semantics(header: true, child: Text(text, style: Theme.of(context).textTheme.titleLarge)),
  );
}

/// An inline error under a form.
class FormError extends StatelessWidget {
  const FormError(this.message, {super.key});

  final String message;

  @override
  Widget build(BuildContext context) => Semantics(
    liveRegion: true,
    child: Row(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Icon(Icons.error_outline, size: 18, color: context.colors.alertText),
        const SizedBox(width: 8),
        Expanded(
          child: Text(
            message,
            style: Theme.of(context).textTheme.bodyMedium?.copyWith(
              color: context.colors.alertText,
              fontWeight: FontWeight.w600,
            ),
          ),
        ),
      ],
    ),
  );
}

/// A small spinner for a busy (so disabled) button.
class ButtonSpinner extends StatelessWidget {
  const ButtonSpinner({super.key});

  @override
  Widget build(BuildContext context) => SizedBox.square(
    dimension: 20,
    child: CircularProgressIndicator(strokeWidth: 2.5, color: context.colors.fg),
  );
}

/// A short local date and time, e.g. `16 Dec 2026, 09:05`.
String formatDateTime(DateTime? value) {
  if (value == null) return '';
  final local = value.toLocal();
  const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
  String two(int n) => n.toString().padLeft(2, '0');
  return '${local.day} ${months[local.month - 1]} ${local.year}, ${two(local.hour)}:${two(local.minute)}';
}

/// The time of day, `09:05`, for board rows.
String formatTime(DateTime? value) {
  if (value == null) return '';
  final local = value.toLocal();
  String two(int n) => n.toString().padLeft(2, '0');
  return '${two(local.hour)}:${two(local.minute)}';
}

void showMessage(BuildContext context, String message) =>
    ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(message)));

/// The widest a screen's content grows: on a tablet the content stays a readable column, centred.
const maxContentWidth = 720.0;
