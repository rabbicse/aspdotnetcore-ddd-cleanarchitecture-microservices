import 'package:flutter/material.dart';

import '../http/api_exception.dart';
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
            const Icon(Icons.cloud_off_outlined, size: 36, color: TransitColors.scarletText),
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
    this.child,
  });

  final String title;
  final String message;
  final IconData icon;

  /// Shown under the message instead of the progress bar (e.g. a saga line).
  final Widget? child;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Panel(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Icon(icon, color: TransitColors.porcelain, size: 22),
              const SizedBox(width: 12),
              Expanded(child: Text(title, style: theme.textTheme.titleLarge)),
            ],
          ),
          const SizedBox(height: 8),
          Text(message, style: theme.textTheme.bodyMedium),
          const SizedBox(height: 20),
          child ?? const LinearProgressIndicator(),
        ],
      ),
    );
  }
}

/// A flat enamel panel: the surface colour with a hairline outline. Never nested.
class Panel extends StatelessWidget {
  const Panel({super.key, required this.child, this.padding = const EdgeInsets.all(20), this.outline});

  final Widget child;
  final EdgeInsetsGeometry padding;

  /// Defaults to the hairline.
  final Color? outline;

  @override
  Widget build(BuildContext context) => DecoratedBox(
    decoration: BoxDecoration(
      color: TransitColors.surface,
      borderRadius: BorderRadius.circular(8),
      border: Border.all(color: outline ?? TransitColors.hairline),
    ),
    child: Padding(padding: padding, child: child),
  );
}

/// A service alert: why something was rejected, declined or failed. Scarlet outline, the reason in words.
class ServiceAlert extends StatelessWidget {
  const ServiceAlert({super.key, required this.title, required this.children});

  final String title;
  final List<Widget> children;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Semantics(
      container: true,
      liveRegion: true,
      child: DecoratedBox(
        decoration: BoxDecoration(
          color: TransitColors.page,
          borderRadius: BorderRadius.circular(6),
          border: Border.all(color: TransitColors.scarlet, width: 1.5),
        ),
        child: Padding(
          padding: const EdgeInsets.fromLTRB(14, 12, 14, 14),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              const Padding(
                padding: EdgeInsets.only(top: 1),
                child: Icon(Icons.report_outlined, color: TransitColors.scarletText, size: 20),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(title, style: theme.textTheme.titleSmall?.copyWith(color: TransitColors.scarletText)),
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

/// A screen's own heading inside its body (the top bar carries the product name).
class ScreenHeading extends StatelessWidget {
  const ScreenHeading(this.title, {super.key, this.subtitle});

  final String title;
  final String? subtitle;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Semantics(header: true, child: Text(title, style: theme.textTheme.headlineSmall)),
        if (subtitle != null) ...[const SizedBox(height: 6), Text(subtitle!, style: theme.textTheme.bodyMedium)],
      ],
    );
  }
}

/// A section title inside a list (Security, history): uppercase tracked, porcelain.
class SectionTitle extends StatelessWidget {
  const SectionTitle(this.text, {super.key, this.padding = const EdgeInsets.fromLTRB(16, 24, 16, 8)});

  final String text;
  final EdgeInsetsGeometry padding;

  @override
  Widget build(BuildContext context) => Padding(
    padding: padding,
    child: Semantics(
      header: true,
      label: text,
      child: ExcludeSemantics(
        child: Text(stationCase(text), style: TransitText.station.copyWith(color: TransitColors.porcelain)),
      ),
    ),
  );
}

/// An inline error under a form.
class FormError extends StatelessWidget {
  const FormError(this.message, {super.key});

  final String message;

  @override
  Widget build(BuildContext context) => Semantics(
    liveRegion: true,
    child: Text(message, style: Theme.of(context).textTheme.bodyMedium?.copyWith(color: TransitColors.scarletText)),
  );
}

/// A small spinner for a busy (so disabled) button.
class ButtonSpinner extends StatelessWidget {
  const ButtonSpinner({super.key});

  @override
  Widget build(BuildContext context) => const SizedBox.square(
    dimension: 20,
    child: CircularProgressIndicator(strokeWidth: 2, color: TransitColors.porcelain),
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

/// Limits [child] to [maxContentWidth], centred, with the full height; on a phone it changes nothing.
class ContentWidth extends StatelessWidget {
  const ContentWidth({super.key, required this.child});

  final Widget child;

  @override
  Widget build(BuildContext context) => LayoutBuilder(
    builder: (context, constraints) => constraints.maxWidth <= maxContentWidth
        ? child
        : Align(
            alignment: Alignment.topCenter,
            child: SizedBox(width: maxContentWidth, height: constraints.maxHeight, child: child),
          ),
  );
}
