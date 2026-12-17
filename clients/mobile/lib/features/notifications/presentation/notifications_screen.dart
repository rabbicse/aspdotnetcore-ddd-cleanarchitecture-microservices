import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/ui/common_widgets.dart';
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

    return RefreshIndicator(
      onRefresh: refresh,
      child: switch (messages.value) {
        null when messages.hasError => ListView(
          children: [ErrorView(error: messages.error!, onRetry: () => ref.invalidate(messagesProvider(customerId)))],
        ),
        null => const Center(child: CircularProgressIndicator()),
        [] => ListView(
          padding: const EdgeInsets.all(32),
          children: [
            const Icon(Icons.inbox_outlined, size: 48),
            const SizedBox(height: 12),
            Text(
              'No messages yet. Pull down to refresh.\nThey go to ${MessagesApi.addressOf(customerId)}',
              textAlign: TextAlign.center,
            ),
          ],
        ),
        final list => ListView.separated(
          itemCount: list.length,
          separatorBuilder: (_, _) => const Divider(height: 1),
          itemBuilder: (context, i) => _MessageTile(message: list[i]),
        ),
      },
    );
  }
}

class _MessageTile extends StatelessWidget {
  const _MessageTile({required this.message});

  final InboxMessage message;

  @override
  Widget build(BuildContext context) {
    return ExpansionTile(
      leading: const Icon(Icons.mail_outline),
      title: Text(message.subject),
      subtitle: Text(formatDateTime(message.receivedOn)),
      expandedCrossAxisAlignment: CrossAxisAlignment.start,
      childrenPadding: const EdgeInsets.fromLTRB(16, 0, 16, 16),
      children: [Text(message.body)],
    );
  }
}
