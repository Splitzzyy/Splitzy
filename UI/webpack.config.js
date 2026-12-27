// webpack.config.js
const TerserPlugin = require('terser-webpack-plugin');

module.exports = (config, options) => {
  if (!options.configuration?.split(',').includes('production')) { // also "production,e2e"
    return config;
  }
  config.mode = 'production';
  config.optimization = {
    minimize: true,
    minimizer: [
      new TerserPlugin({
        terserOptions: {
          compress: {
            drop_console: false,
            pure_funcs: [
              'console.log',
              'console.info',
              'console.warn',
              'console.debug',
              'console.trace'
            ]
          }
        },
        extractComments: false
      })
    ]
  };
  return config;
};
