/** @type {import('next').NextConfig} */
const nextConfig = {
  reactStrictMode: true,

  // No `X-Powered-By: Next.js` - it tells a visitor nothing they need and an attacker which stack to try
  poweredByHeader: false,

  // A self-contained server in .next/standalone, which the production Docker image runs
  output: 'standalone',

  // Enable Typed Routes (stable in Next.js 15.5)
  typedRoutes: true,

  experimental: {
    // Optional: Enable Turbopack for development (beta)
    // turbo: {
    //   rules: {
    //     // Custom Turbopack rules if needed
    //   }
    // }
  },
};

module.exports = nextConfig;
