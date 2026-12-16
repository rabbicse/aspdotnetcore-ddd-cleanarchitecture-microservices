import 'dart:typed_data';

import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:image_picker/image_picker.dart';

import '../domain/customer.dart';

/// A file the user chose to upload.
class PickedDocument {
  const PickedDocument({required this.name, required this.bytes});

  final String name;
  final Uint8List bytes;
}

/// Lets the user take or choose a photo; replaced by a fake in widget tests.
abstract interface class DocumentPicker {
  Future<PickedDocument?> pick(DocumentKind kind, {required bool fromCamera});
}

class ImagePickerDocumentPicker implements DocumentPicker {
  ImagePickerDocumentPicker([ImagePicker? picker]) : _picker = picker ?? ImagePicker();

  final ImagePicker _picker;

  @override
  Future<PickedDocument?> pick(DocumentKind kind, {required bool fromCamera}) async {
    final file = await _picker.pickImage(
      source: fromCamera ? ImageSource.camera : ImageSource.gallery,
      preferredCameraDevice: kind == DocumentKind.selfie ? CameraDevice.front : CameraDevice.rear,
      // Keep photos well under KYC's 10 MiB limit.
      maxWidth: 2000,
      maxHeight: 2000,
      imageQuality: 85,
    );
    if (file == null) return null;
    return PickedDocument(name: file.name, bytes: await file.readAsBytes());
  }
}

final documentPickerProvider = Provider<DocumentPicker>((ref) => ImagePickerDocumentPicker());
