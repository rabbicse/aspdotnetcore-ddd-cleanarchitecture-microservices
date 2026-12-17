import '../../../core/http/api_client.dart';

/// One message Notification sent to the customer.
class InboxMessage {
  const InboxMessage({required this.id, required this.subject, required this.body, this.receivedOn});

  /// Reads a message leniently: the sandbox's field names are matched case-insensitively, with common aliases.
  factory InboxMessage.fromJson(Map<String, dynamic> json) {
    final fields = {for (final e in json.entries) e.key.toLowerCase(): e.value};
    String? pick(List<String> names) {
      for (final name in names) {
        final value = fields[name];
        if (value is String && value.isNotEmpty) return value;
      }
      return null;
    }

    return InboxMessage(
      id: pick(['id', 'messageid']) ?? '',
      subject: pick(['subject', 'title']) ?? '(no subject)',
      body: pick(['body', 'text', 'snippet', 'content']) ?? '',
      receivedOn: DateTime.tryParse(pick(['createdon', 'senton', 'receivedon', 'created', 'date']) ?? ''),
    );
  }

  final String id;
  final String subject;
  final String body;
  final DateTime? receivedOn;
}

/// The message sandbox: where the Notification service's emails land in the local stack.
class MessagesApi {
  MessagesApi(this._client);

  final ApiClient _client;

  /// The fake address Notification derives from the customer id (it never sees personal data).
  static String addressOf(String customerId) => 'customer-$customerId@wallet.example';

  /// Newest first.
  Future<List<InboxMessage>> messagesFor(String customerId) async {
    final response = await _client.get('/api/messages', query: {'to': addressOf(customerId)});
    final body = response.body;
    final List<dynamic> items = switch (body) {
      final List<dynamic> list => list,
      final Map<String, dynamic> map => (map['messages'] ?? map['items'] ?? const []) as List<dynamic>,
      _ => const [],
    };
    final messages = [for (final item in items) InboxMessage.fromJson(item as Map<String, dynamic>)];
    messages.sort((a, b) => (b.receivedOn ?? DateTime(0)).compareTo(a.receivedOn ?? DateTime(0)));
    return messages;
  }
}
