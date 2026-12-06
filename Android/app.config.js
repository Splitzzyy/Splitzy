// Reads app.json and lets the server URLs be overridden at build time without editing it:
//   SPLITZY_API_BASE_URL=https://api.example.com SPLITZY_WEB_BASE_URL=https://example.com npx expo start
// For EAS builds, set these under "env" in an eas.json build profile.
module.exports = ({ config }) => ({
  ...config,
  extra: {
    ...config.extra,
    apiBaseUrl: process.env.SPLITZY_API_BASE_URL || config.extra.apiBaseUrl,
    webBaseUrl: process.env.SPLITZY_WEB_BASE_URL || config.extra.webBaseUrl,
  },
});
