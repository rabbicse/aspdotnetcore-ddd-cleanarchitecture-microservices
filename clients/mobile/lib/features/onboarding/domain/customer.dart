/// KYC verification status, as KYC reports it.
enum KycStatus {
  pending,
  verified,
  rejected,
  unknown;

  static KycStatus parse(String? value) => switch (value?.toLowerCase()) {
    'pending' => pending,
    'verified' => verified,
    'rejected' => rejected,
    _ => unknown,
  };

  bool get isFinal => this == verified || this == rejected;
}

/// The customer as KYC's read side returns it (`GET /api/customers/{id}`).
class Customer {
  const Customer({
    required this.id,
    required this.firstName,
    required this.lastName,
    required this.status,
    this.rejectionReason,
    this.documents = const [],
  });

  factory Customer.fromJson(Map<String, dynamic> json) => Customer(
    id: json['id'] as String,
    firstName: json['firstName'] as String? ?? '',
    lastName: json['lastName'] as String? ?? '',
    status: KycStatus.parse(json['status'] as String?),
    rejectionReason: json['rejectionReason'] as String?,
    documents: [
      for (final doc in (json['documents'] as List<dynamic>? ?? const []))
        CustomerDocument.fromJson(doc as Map<String, dynamic>),
    ],
  );

  final String id;
  final String firstName;
  final String lastName;
  final KycStatus status;
  final String? rejectionReason;
  final List<CustomerDocument> documents;

  String get fullName => '$firstName $lastName'.trim();
}

/// An uploaded document's metadata.
class CustomerDocument {
  const CustomerDocument({required this.documentId, required this.kind, required this.uploadedAt});

  factory CustomerDocument.fromJson(Map<String, dynamic> json) => CustomerDocument(
    documentId: json['documentId'] as String,
    kind: DocumentKind.parse(json['kind'] as String?),
    uploadedAt: DateTime.tryParse(json['uploadedAt'] as String? ?? ''),
  );

  final String documentId;
  final DocumentKind kind;
  final DateTime? uploadedAt;
}

/// What a document is; the names are KYC's.
enum DocumentKind {
  identityDocument('IdentityDocument', 'Identity document'),
  selfie('Selfie', 'Selfie'),
  proofOfAddress('ProofOfAddress', 'Proof of address');

  const DocumentKind(this.apiName, this.label);

  final String apiName;
  final String label;

  static DocumentKind parse(String? value) =>
      values.firstWhere((k) => k.apiName.toLowerCase() == value?.toLowerCase(), orElse: () => identityDocument);
}

/// What the user enters to register.
class NewCustomer {
  const NewCustomer({
    required this.firstName,
    required this.lastName,
    required this.dateOfBirth,
    this.city,
    this.country,
  });

  final String firstName;
  final String lastName;
  final DateTime dateOfBirth;
  final String? city;
  final String? country;

  Map<String, dynamic> toJson() {
    final hasAddress = (city?.isNotEmpty ?? false) || (country?.isNotEmpty ?? false);
    return {
      'firstName': firstName,
      'lastName': lastName,
      'dob':
          '${dateOfBirth.year.toString().padLeft(4, '0')}-'
          '${dateOfBirth.month.toString().padLeft(2, '0')}-'
          '${dateOfBirth.day.toString().padLeft(2, '0')}',
      if (hasAddress)
        'customerAddress': {
          if (city?.isNotEmpty ?? false) 'city': city,
          if (country?.isNotEmpty ?? false) 'country': country,
        },
    };
  }
}
