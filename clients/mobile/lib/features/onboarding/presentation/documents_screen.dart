import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/providers.dart';
import '../../../core/http/api_exception.dart';
import '../../../core/ui/common_widgets.dart';
import '../../../core/saga/saga.dart';
import '../../../core/ui/list_group.dart';
import '../../../core/ui/money_widgets.dart';
import '../../../core/ui/shell.dart';
import '../../../core/ui/theme.dart';
import '../application/onboarding_providers.dart';
import '../data/document_picker.dart';
import '../data/kyc_api.dart';
import '../domain/customer.dart';
import 'kyc_status_view.dart';

/// The Identity tab: the KYC line, then the identity document, selfie and proof of address, uploaded straight to
/// object storage with presigned URLs.
class DocumentsScreen extends ConsumerStatefulWidget {
  const DocumentsScreen({super.key, required this.customerId});

  final String customerId;

  @override
  ConsumerState<DocumentsScreen> createState() => _DocumentsScreenState();
}

class _DocumentsScreenState extends ConsumerState<DocumentsScreen> {
  /// Uploaded in this session; KYC lists them on the customer a moment later (eventual consistency).
  final _uploaded = <DocumentKind>{};
  DocumentKind? _uploading;

  Future<void> _upload(DocumentKind kind, {required bool fromCamera}) async {
    final picked = await ref.read(documentPickerProvider).pick(kind, fromCamera: fromCamera);
    if (picked == null || !mounted) return;
    final contentType = documentContentType(picked.name);
    if (contentType == null) {
      showMessage(context, 'Choose a JPEG, PNG or PDF file.');
      return;
    }
    setState(() => _uploading = kind);
    try {
      await ref
          .read(kycApiProvider)
          .uploadDocument(customerId: widget.customerId, kind: kind, contentType: contentType, bytes: picked.bytes);
      if (!mounted) return;
      setState(() => _uploaded.add(kind));
      showMessage(context, '${kind.label} uploaded.');
    } on Object catch (e) {
      if (mounted) showMessage(context, describeError(e));
    } finally {
      if (mounted) setState(() => _uploading = null);
    }
  }

  @override
  Widget build(BuildContext context) {
    final onFile = ref.watch(customerProvider(widget.customerId)).value?.documents ?? const <CustomerDocument>[];
    return BandedScroll(
      header: const BandHeading(
        'Identity',
        subtitle: 'Your KYC status and documents. Photos go straight to secure storage; nothing is kept on this phone.',
      ),
      lead: KycLinePanel(customerId: widget.customerId),
      children: [
        const SectionTitle('Documents'),
        ListGroup(
          children: [
            for (final kind in DocumentKind.values)
              _DocumentTile(
                kind: kind,
                done: _uploaded.contains(kind) || onFile.any((d) => d.kind == kind),
                busy: _uploading == kind,
                enabled: _uploading == null,
                onCamera: () => _upload(kind, fromCamera: true),
                onGallery: () => _upload(kind, fromCamera: false),
              ),
          ],
        ),
      ],
    );
  }
}

class _DocumentTile extends StatelessWidget {
  const _DocumentTile({
    required this.kind,
    required this.done,
    required this.busy,
    required this.enabled,
    required this.onCamera,
    required this.onGallery,
  });

  final DocumentKind kind;
  final bool done;
  final bool busy;
  final bool enabled;
  final VoidCallback onCamera;
  final VoidCallback onGallery;

  IconData get _icon => switch (kind) {
    DocumentKind.identityDocument => Icons.badge_outlined,
    DocumentKind.selfie => Icons.face_outlined,
    DocumentKind.proofOfAddress => Icons.home_outlined,
  };

  @override
  Widget build(BuildContext context) {
    return ListTile(
      contentPadding: const EdgeInsets.only(left: 16, right: 4),
      leading: IconChip(line: TransitLine.identity, icon: _icon, size: 38),
      title: Text(kind.label),
      subtitle: Row(
        children: [
          Icon(
            done ? Icons.check_circle : Icons.radio_button_unchecked,
            size: 14,
            color: done ? context.colors.line(TransitLine.moneyIn) : context.colors.muted,
          ),
          const SizedBox(width: 6),
          Flexible(child: Text(done ? 'Uploaded' : 'Not uploaded yet')),
        ],
      ),
      trailing: busy
          ? const Padding(
              padding: EdgeInsets.all(14),
              child: SizedBox.square(dimension: 20, child: CircularProgressIndicator(strokeWidth: 2)),
            )
          : Row(
              mainAxisSize: MainAxisSize.min,
              children: [
                IconButton(
                  tooltip: 'Take a photo',
                  icon: const Icon(Icons.photo_camera_outlined),
                  onPressed: enabled ? onCamera : null,
                ),
                IconButton(
                  tooltip: 'Choose from gallery',
                  icon: const Icon(Icons.photo_library_outlined),
                  onPressed: enabled ? onGallery : null,
                ),
              ],
            ),
    );
  }
}
