import { createHttpClient } from "./http";
import { kycApi } from "./kyc";
import { sandboxApi } from "./sandbox";
import { walletApi } from "./wallet";

/** The browser's API: every call goes to this app's /backend proxy. */
const http = createHttpClient();

export const api = {
  kyc: kycApi(http),
  wallet: walletApi(http),
  sandbox: sandboxApi(http),
};

export { ApiError } from "./http";
