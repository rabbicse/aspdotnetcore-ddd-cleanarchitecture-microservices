import { createHmac } from "node:crypto";

/**
 * RFC 6238 TOTP (SHA-1, 6 digits, 30 s), the authenticator app of the browser tests. Chabi accepts the current
 * 30-second code and the ones just before and after it, and once a code is used neither it nor any earlier one works
 * again: {@link TotpDevice.nextCode} hands out a fresh time step each call, waiting when it would run ahead of the
 * clock.
 */

const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

export function base32Decode(value: string): Buffer {
  const clean = value.toUpperCase().replace(/[\s=-]/g, "");
  let bits = 0;
  let buffer = 0;
  const bytes: number[] = [];
  for (const char of clean) {
    const index = alphabet.indexOf(char);
    if (index < 0) throw new Error(`Not base32: ${char}`);
    buffer = (buffer << 5) | index;
    bits += 5;
    if (bits >= 8) {
      bits -= 8;
      bytes.push((buffer >> bits) & 0xff);
    }
  }
  return Buffer.from(bytes);
}

/** The code for one time step (RFC 4226 HOTP with the step as counter). */
export function hotp(secret: Buffer, counter: number, digits = 6): string {
  const message = Buffer.alloc(8);
  message.writeBigUInt64BE(BigInt(counter));
  const digest = createHmac("sha1", secret).update(message).digest();
  const offset = digest[digest.length - 1] & 0x0f;
  const binary = digest.readUInt32BE(offset) & 0x7fffffff;
  return String(binary % 10 ** digits).padStart(digits, "0");
}

export const step = (nowMs: number) => Math.floor(nowMs / 30_000);

export class TotpDevice {
  private readonly secret: Buffer;
  private lastStep = -1;

  constructor(base32Secret: string) {
    this.secret = base32Decode(base32Secret);
  }

  /** A code Chabi has not seen yet: the current step, or the next one (accepted as "just after"). */
  async nextCode(): Promise<string> {
    for (;;) {
      const now = step(Date.now());
      const candidate = Math.max(now, this.lastStep + 1);
      if (candidate <= now + 1) {
        this.lastStep = candidate;
        return hotp(this.secret, candidate);
      }
      await new Promise((resolve) => setTimeout(resolve, 1_000));
    }
  }
}
