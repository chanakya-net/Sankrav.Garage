# Same shape as the Sankrav Retail web image: Bun installs and builds, Node runs the
# bundled server. Pinned by digest so a rebuild of a given commit cannot pick up a
# different base.
FROM node:24-slim@sha256:c86ecead9e55a5210ac1727de38a4ca840bf03dcaf34dc9749addbf383b1920c AS build
WORKDIR /app

ENV BUN_INSTALL=/root/.bun
ENV PATH=$BUN_INSTALL/bin:$PATH
RUN apt-get update \
	&& apt-get install -y --no-install-recommends curl ca-certificates unzip \
	&& rm -rf /var/lib/apt/lists/* \
	&& curl -fsSL https://bun.sh/install | bash -s -- bun-v1.4.5

# Workspace manifests first, so the install layer is reused until a dependency changes.
COPY src/package.json src/bun.lock src/
COPY src/frontend/sankrav-garage/package.json src/frontend/sankrav-garage/
COPY src/frontend/shared/ui/package.json src/frontend/shared/ui/
RUN cd src && bun install --frozen-lockfile

COPY src/frontend/shared/ src/frontend/shared/
COPY src/frontend/sankrav-garage/ src/frontend/sankrav-garage/
WORKDIR /app/src/frontend/sankrav-garage

# ng build, then the service-worker finalizer (which keeps /api out of every cache),
# then the Node server bundle.
RUN bun run build

FROM node:24-slim@sha256:c86ecead9e55a5210ac1727de38a4ca840bf03dcaf34dc9749addbf383b1920c AS runtime
WORKDIR /app

# The bundled server needs the Node executable only. Remove npm so its unused
# package-management dependencies do not add attack surface. The upgrades match
# the Retail image on the same pinned base; drop each once the base includes its fix.
RUN apt-get update \
	&& DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends --only-upgrade \
		apt bsdutils libapt-pkg6.0 libblkid1 libc-bin libc6 libmount1 libpam-modules libpam-modules-bin \
		libpam-runtime libpam0g libsmartcols1 libuuid1 libzstd1 login mount passwd util-linux util-linux-extra zlib1g \
	&& rm -rf /var/lib/apt/lists/* \
	&& rm -rf /usr/local/lib/node_modules/npm \
	&& rm -f /usr/local/bin/npm /usr/local/bin/npx

# server.mjs bundles express and the /api proxy, so the runtime image needs
# neither package.json nor node_modules.
COPY --from=build /app/src/frontend/sankrav-garage/dist /app/dist

ENV NODE_ENV=production \
    PORT=4000

EXPOSE 4000

USER node

CMD ["node", "dist/sankrav-garage/server/server.mjs"]
