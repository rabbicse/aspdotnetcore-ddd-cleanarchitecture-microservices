import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/ui/common_widgets.dart';
import '../../../core/ui/list_group.dart';
import '../../../core/ui/money_widgets.dart';
import '../../../core/ui/shell.dart';
import '../../../core/ui/theme.dart';
import '../application/messages_provider.dart';
import '../data/messages_api.dart';

/// The emails the Notification service sent the customer (read from the local message sandbox).
class NotificationsScreen extends ConsumerWidget {
  const NotificationsScreen({super.key, required this.customerId});

  final String customerId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final messages = ref.watch(messagesProvider(customerId));
    Future<void> refresh() => ref.refresh(messagesProvider(customerId).future);
    final theme = Theme.of(context);
    final address = MessagesApi.addressOf(customerId);

    return RefreshIndicator(
      onRefresh: refresh,
      child: BandedScroll(
        alwaysScrolls: true,
        header: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            const BandHeading('Inbox', subtitle: 'Emails the Notification service sent you, newest first.'),
            const SizedBox(height: 8),
            SelectableText(address, style: WalletText.mono.copyWith(color: context.colors.onHeaderMuted)),
          ],
        ),
        children: [
          const SizedBox(height: 16),
          switch (messages.value) {
            null when messages.hasError => ErrorView(
              error: messages.error!,
              onRetry: () => ref.invalidate(messagesProvider(customerId)),
            ),
            null => const Padding(
              padding: EdgeInsets.symmetric(vertical: 32),
              child: Center(child: CircularProgressIndicator()),
            ),
            [] => Padding(
              padding: const EdgeInsets.symmetric(vertical: 32, horizontal: 16),
              child: Column(
                children: [
                  Icon(Icons.inbox_outlined, size: 40, color: context.colors.muted),
                  const SizedBox(height: 12),
                  Text(
                    'No messages yet. Pull down to refresh.',
                    textAlign: TextAlign.center,
                    style: theme.textTheme.bodyLarge?.copyWith(color: context.colors.muted),
                  ),
                ],
              ),
            ),
            final list => ListGroup(children: [for (final message in list) _MessageTile(message: message)]),
          },
        ],
      ),
    );
  }
}

class _MessageTile extends StatelessWidget {
  const _MessageTile({required this.message});

  final InboxMessage message;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return ExpansionTile(
      leading: const IconChip(line: null, icon: Icons.mail_outline, size: 38),
      title: Text(message.subject, style: theme.textTheme.titleMedium),
      subtitle: Text(formatDateTime(message.receivedOn), style: theme.textTheme.bodySmall),
      expandedCrossAxisAlignment: CrossAxisAlignment.start,
      childrenPadding: const EdgeInsets.fromLTRB(16, 0, 16, 16),
      children: [Text(message.body, style: theme.textTheme.bodyMedium)],
    );
  }
}
