/** Cookie names of the session (lib/server/session.ts), shared with proxy.ts, which must not import next/headers. */
export const accessCookie = "wallet_at";
export const refreshCookie = "wallet_rt";
export const mfaCookie = "wallet_mfa";
export const deviceCookie = "wallet_dt";
