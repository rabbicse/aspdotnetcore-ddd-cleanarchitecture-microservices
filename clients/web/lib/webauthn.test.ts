import { describe, expect, it } from "vitest";
import { base64UrlToBytes, bytesToBase64Url, credentialToJson, toCreationOptions, toRequestOptions } from "./webauthn";

const bytes = (...values: number[]) => new Uint8Array(values);

describe("base64url", () => {
  it("round-trips without padding, with - and _", () => {
    const value = bytes(0xfb, 0xff, 0xbf, 0x00, 0x01);
    const encoded = bytesToBase64Url(value);
    expect(encoded).toBe("-_-_AAE");
    expect(Array.from(base64UrlToBytes(encoded))).toEqual(Array.from(value));
  });

  it("encodes an ArrayBuffer and a view of part of one", () => {
    const buffer = bytes(1, 2, 3, 4).buffer;
    expect(bytesToBase64Url(buffer)).toBe("AQIDBA");
    expect(bytesToBase64Url(new Uint8Array(buffer, 1, 2))).toBe("AgM");
  });
});

describe("options from Chabi", () => {
  it("decodes the binary fields of creation options and keeps the rest", () => {
    const options = toCreationOptions({
      rp: { id: "localhost", name: "Digital wallet" },
      user: { id: "AQID", name: "ada@example.com", displayName: "Ada" },
      challenge: "BAUG",
      pubKeyCredParams: [{ type: "public-key", alg: -7 }],
      timeout: 300000,
      excludeCredentials: [{ type: "public-key", id: "Bwg", transports: ["usb"] }],
      authenticatorSelection: { residentKey: "required", userVerification: "required" },
      attestation: "none",
      extensions: { credProps: true },
    });
    expect(Array.from(options.challenge as Uint8Array)).toEqual([4, 5, 6]);
    expect(Array.from(options.user.id as Uint8Array)).toEqual([1, 2, 3]);
    expect(options.user.name).toBe("ada@example.com");
    expect(Array.from(options.excludeCredentials![0].id as Uint8Array)).toEqual([7, 8]);
    expect(options.excludeCredentials![0].transports).toEqual(["usb"]);
    expect(options.rp.id).toBe("localhost");
    expect(options.authenticatorSelection?.residentKey).toBe("required");
    expect(options.extensions).toEqual({ credProps: true });
  });

  it("decodes request options; an empty allow list stays empty (passkeys)", () => {
    const options = toRequestOptions({ challenge: "AQ", rpId: "localhost", allowCredentials: [], userVerification: "required", timeout: 1 });
    expect(Array.from(options.challenge as Uint8Array)).toEqual([1]);
    expect(options.allowCredentials).toEqual([]);
    expect(options.rpId).toBe("localhost");
  });
});

describe("credentialToJson", () => {
  it("serialises a registration like toJSON(), with credProps", () => {
    const json = credentialToJson({
      id: "AQI",
      rawId: bytes(1, 2).buffer,
      type: "public-key",
      authenticatorAttachment: "platform",
      response: { clientDataJSON: bytes(3).buffer, attestationObject: bytes(4, 5).buffer, getTransports: () => ["internal"] },
      getClientExtensionResults: () => ({ credProps: { rk: true } }),
    });
    expect(json).toEqual({
      id: "AQI",
      rawId: "AQI",
      type: "public-key",
      authenticatorAttachment: "platform",
      response: { clientDataJSON: "Aw", attestationObject: "BAU", transports: ["internal"] },
      clientExtensionResults: { credProps: { rk: true } },
    });
  });

  it("serialises an assertion; a missing user handle is left out", () => {
    const json = credentialToJson({
      id: "AQI",
      rawId: bytes(1, 2).buffer,
      type: "public-key",
      response: { clientDataJSON: bytes(3).buffer, authenticatorData: bytes(6).buffer, signature: bytes(7).buffer, userHandle: null },
    });
    expect(json.response).toEqual({ clientDataJSON: "Aw", authenticatorData: "Bg", signature: "Bw" });
    expect(json.clientExtensionResults).toEqual({});
  });
});
