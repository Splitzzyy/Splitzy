// The webpack of Angular's builder; another copy, as in node_modules/webpack, breaks the build
const { DefinePlugin } = require(require.resolve('webpack', { paths: [require.resolve('@angular-devkit/build-angular/package.json')] }));

// Angular sets these only while minifying, after webpack has decided which code is used. Set here, its development code
// is left out of production builds: 76 kB less before the first page.
module.exports = config => {
  if (config.mode === 'production') {
    config.plugins.push(new DefinePlugin({ ngDevMode: 'false', ngI18nClosureMode: 'false', ngJitMode: 'false', ngServerMode: 'false' }));
  }
  return config;
};
