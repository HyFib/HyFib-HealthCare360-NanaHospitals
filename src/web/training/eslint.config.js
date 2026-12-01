// ESLint for the training portal: the rules of every HC360 web package (../eslint.config.js), with the globals of where
// each file runs. The Worker, the proxy and the library run in the Workers runtime (and the library in Node, for the tests), the
// pages in the browser, the content build, scripts, the Node server (node/) and tests in Node.
import globals from 'globals';
import web from '../eslint.config.js';

export default [
  // What local runs leave here (README.md, "Running it locally"): Wrangler's bundles, and the folder it serves.
  { ignores: ['.wrangler/**', 'dist/**'] },
  ...web,
  {
    files: ['worker.mjs', 'proxy.mjs', 'lib/**/*.mjs'],
    languageOptions: { globals: globals.serviceworker },
  },
  {
    files: ['ui/**/*.js'],
    languageOptions: { globals: globals.browser },
  },
  {
    files: ['content/**/*.mjs', 'scripts/**/*.mjs', 'node/**/*.mjs', 'test/**/*.{js,mjs}', '*.config.js'],
    languageOptions: { globals: globals.node },
  },
  {
    // The end-to-end test runs in Node and hands Playwright functions that run in the page.
    files: ['e2e/**/*.mjs'],
    languageOptions: { globals: { ...globals.node, ...globals.browser } },
  },
];
