import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/dev/dev_journal.dart';
import '../core/saga/saga.dart';
import '../core/ui/saga_line.dart';
import '../core/ui/theme.dart';
import 'providers.dart';

/// The top-bar button that opens the developer panel.
class DeveloperButton extends StatelessWidget {
  const DeveloperButton({super.key});

  @override
  Widget build(BuildContext context) => IconButton(
    key: const Key('developerPanel'),
    tooltip: 'Developer',
    icon: const Icon(Icons.terminal),
    onPressed: () => showDeveloperPanel(context),
  );
}

/// The developer panel as a bottom sheet: the live journal of HTTP calls and realtime pushes.
Future<void> showDeveloperPanel(BuildContext context) => showModalBottomSheet<void>(
  context: context,
  isScrollControlled: true,
  useSafeArea: true,
  builder: (context) => DraggableScrollableSheet(
    expand: false,
    initialChildSize: 0.72,
    minChildSize: 0.35,
    maxChildSize: 0.95,
    builder: (context, scrollController) => DeveloperPanel(scrollController: scrollController),
  ),
);

class DeveloperPanel extends ConsumerWidget {
  const DeveloperPanel({super.key, this.scrollController});

  final ScrollController? scrollController;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final journal = ref.watch(devJournalProvider);
    final theme = Theme.of(context);
    return ListenableBuilder(
      listenable: journal,
      builder: (context, _) {
        final entries = journal.entries;
        final calls = entries.where((e) => e.kind == JournalKind.http).length;
        final pushes = entries.length - calls;
        return CustomScrollView(
          controller: scrollController,
          slivers: [
            SliverPadding(
              padding: const EdgeInsets.fromLTRB(20, 0, 12, 8),
              sliver: SliverToBoxAdapter(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Row(
                      children: [
                        Expanded(
                          child: Semantics(header: true, child: Text('Developer', style: theme.textTheme.titleLarge)),
                        ),
                        TextButton.icon(
                          key: const Key('clearJournal'),
                          onPressed: entries.isEmpty ? null : journal.clear,
                          icon: const Icon(Icons.delete_sweep_outlined, size: 20),
                          label: const Text('Clear'),
                        ),
                      ],
                    ),
                    Text(
                      '$calls ${calls == 1 ? 'call' : 'calls'} and $pushes ${pushes == 1 ? 'push' : 'pushes'}, '
                      'newest first. Bodies, tokens and passwords are never recorded.',
                      style: theme.textTheme.bodySmall?.copyWith(color: TransitColors.muted),
                    ),
                    const SizedBox(height: 12),
                    const Wrap(
                      spacing: 16,
                      runSpacing: 8,
                      children: [
                        LineChip(line: TransitLine.moneyIn),
                        LineChip(line: TransitLine.transfer),
                        LineChip(line: TransitLine.withdrawal),
                        LineChip(line: TransitLine.identity),
                      ],
                    ),
                    const SizedBox(height: 12),
                    const Divider(),
                  ],
                ),
              ),
            ),
            if (entries.isEmpty)
              SliverPadding(
                padding: const EdgeInsets.fromLTRB(20, 24, 20, 32),
                sliver: SliverToBoxAdapter(
                  child: Text(
                    'Nothing yet. Every request through the gateway and every realtime push shows here as it '
                    'happens.',
                    key: const Key('journalEmpty'),
                    style: theme.textTheme.bodyMedium,
                  ),
                ),
              )
            else
              SliverList.separated(
                itemCount: entries.length,
                itemBuilder: (context, i) => _EntryRow(entry: entries[i]),
                separatorBuilder: (_, _) => const Divider(indent: 20, endIndent: 20),
              ),
            const SliverToBoxAdapter(child: SizedBox(height: 24)),
          ],
        );
      },
    );
  }
}

class _EntryRow extends StatelessWidget {
  const _EntryRow({required this.entry});

  final JournalEntry entry;

  String get _semantics {
    final parts = <String>[
      if (entry.kind == JournalKind.http) '${entry.method} ${entry.target}' else 'Realtime ${entry.target}',
      if (entry.status != null) 'status ${entry.status}',
      if (entry.error != null) entry.error!,
      if (entry.elapsedMs != null) '${entry.elapsedMs} milliseconds',
      if (entry.line != null) '${entry.line!.label} line',
      if (entry.idempotencyKey != null) 'idempotency key ${entry.idempotencyKey}',
      if (entry.replayed) 'replayed',
      if (entry.correlationId != null) 'correlation id ${entry.correlationId}',
      if (entry.detail != null && entry.detail!.isNotEmpty) entry.detail!,
    ];
    return parts.join(', ');
  }

  @override
  Widget build(BuildContext context) {
    const mono = TransitText.mono;
    final statusText = entry.error ?? entry.status?.toString();
    final statusColor = entry.failed ? TransitColors.scarletText : TransitColors.porcelain;
    return Semantics(
      container: true,
      label: _semantics,
      child: ExcludeSemantics(
        child: Padding(
          padding: const EdgeInsets.fromLTRB(20, 12, 20, 12),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Padding(
                padding: const EdgeInsets.only(top: 3),
                child: _LineDot(line: entry.line),
              ),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Row(
                      children: [
                        Text(
                          entry.method,
                          style: mono.copyWith(color: TransitColors.porcelain, fontWeight: FontWeight.w600),
                        ),
                        if (statusText != null) ...[
                          const SizedBox(width: 10),
                          Text(
                            statusText,
                            style: mono.copyWith(color: statusColor, fontWeight: FontWeight.w600),
                          ),
                        ],
                        if (entry.elapsedMs != null) ...[
                          const SizedBox(width: 10),
                          Text('${entry.elapsedMs} ms', style: mono.copyWith(color: TransitColors.faint)),
                        ],
                        if (entry.replayed) ...[
                          const SizedBox(width: 10),
                          Text('replayed', style: mono.copyWith(color: TransitColors.porcelain)),
                        ],
                        const Spacer(),
                        Text(_clock(entry.at), style: mono.copyWith(color: TransitColors.faint)),
                      ],
                    ),
                    const SizedBox(height: 3),
                    Text(entry.target, style: mono.copyWith(color: TransitColors.porcelain)),
                    if (entry.detail != null && entry.detail!.isNotEmpty) _Meta(label: null, value: entry.detail!),
                    if (entry.idempotencyKey != null) _Meta(label: 'Idempotency-Key', value: entry.idempotencyKey!),
                    if (entry.correlationId != null) _Meta(label: 'X-Correlation-Id', value: entry.correlationId!),
                    if (entry.traceparent != null) _Meta(label: 'traceparent', value: entry.traceparent!),
                    if (entry.authorized) const _Meta(label: 'Authorization', value: 'Bearer [redacted]'),
                  ],
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }

  static String _clock(DateTime at) {
    final t = at.toLocal();
    String two(int n) => n.toString().padLeft(2, '0');
    return '${two(t.hour)}:${two(t.minute)}:${two(t.second)}';
  }
}

class _Meta extends StatelessWidget {
  const _Meta({required this.label, required this.value});

  final String? label;
  final String value;

  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.only(top: 3),
    child: Text.rich(
      TextSpan(
        children: [
          if (label != null)
            TextSpan(
              text: '$label  ',
              style: const TextStyle(color: TransitColors.faint),
            ),
          TextSpan(text: value),
        ],
      ),
      style: TransitText.mono,
    ),
  );
}

/// The line tag: a station dot in the line's ink; a hollow ring for calls outside the four lines.
class _LineDot extends StatelessWidget {
  const _LineDot({required this.line});

  final TransitLine? line;

  @override
  Widget build(BuildContext context) {
    final l = line;
    return Container(
      width: 12,
      height: 12,
      decoration: BoxDecoration(
        shape: BoxShape.circle,
        color: l == null ? Colors.transparent : TransitColors.ink(l),
        border: Border.all(color: l == null ? TransitColors.faint : TransitColors.page, width: l == null ? 1.5 : 2),
      ),
    );
  }
}
