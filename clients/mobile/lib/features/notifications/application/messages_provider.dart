import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../data/messages_api.dart';

/// The customer's messages from the sandbox; pull to refresh.
final messagesProvider = FutureProvider.autoDispose.family<List<InboxMessage>, String>(
  (ref, customerId) => ref.watch(messagesApiProvider).messagesFor(customerId),
);
