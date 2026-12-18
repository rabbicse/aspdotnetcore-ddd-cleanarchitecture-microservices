# Web client (Next.js, standalone output). Build from clients/web:
#   docker build -t wallet-web:local clients/web
# Runtime settings are environment variables (README.md): GATEWAY_URL, SANDBOX_URL, REALTIME_PUBLIC_URL, AUTH_MODE,
# CHABI_URL, CHABI_CLIENT_ID (KYC_API_URL / WALLET_API_URL bypass the gateway). Nothing secret is baked into the image.

ARG NODE_IMAGE=node:24-alpine

FROM ${NODE_IMAGE} AS deps
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund

FROM ${NODE_IMAGE} AS build
WORKDIR /app
ENV NEXT_TELEMETRY_DISABLED=1
# The build-time default for the auth mode; AUTH_MODE overrides it when the container starts.
ARG NEXT_PUBLIC_AUTH_MODE=none
ENV NEXT_PUBLIC_AUTH_MODE=${NEXT_PUBLIC_AUTH_MODE}
COPY --from=deps /app/node_modules ./node_modules
COPY . .
RUN npm run build

FROM ${NODE_IMAGE} AS runtime
WORKDIR /app
ENV NODE_ENV=production \
    NEXT_TELEMETRY_DISABLED=1 \
    HOSTNAME=0.0.0.0 \
    PORT=3000
# The standalone server carries only the node_modules it needs.
COPY --from=build --chown=node:node /app/.next/standalone ./
COPY --from=build --chown=node:node /app/.next/static ./.next/static
COPY --from=build --chown=node:node /app/public ./public
USER node
EXPOSE 3000
HEALTHCHECK --interval=10s --timeout=3s --start-period=10s --retries=5 \
  CMD wget -q -O /dev/null http://127.0.0.1:3000/api/health || exit 1
CMD ["node", "server.js"]
