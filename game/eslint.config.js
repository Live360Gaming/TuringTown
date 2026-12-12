import globals from 'globals';

// Only the checks a build does not make. Vite already fails on an import of a name a module does not export, but a name
// used with no import at all builds fine and throws in the browser (v0.0.21's lobby lost its createTextButton import that
// way), so `npm run lint` checks every name is defined. CI runs it before the tests.

// Browser globals that read like ordinary variables (the window's own name, status, event, close ...). A lost import or
// a typo with one of these names would pass no-undef and quietly use the window's, so they are refused bare: write
// window.name and so on when the window's is meant.
const CONFUSING_GLOBALS = [
    'addEventListener', 'blur', 'close', 'closed', 'confirm', 'defaultStatus', 'defaultstatus', 'event', 'external',
    'find', 'focus', 'frameElement', 'frames', 'history', 'innerHeight', 'innerWidth', 'length', 'location',
    'locationbar', 'menubar', 'moveBy', 'moveTo', 'name', 'onblur', 'onerror', 'onfocus', 'onload', 'onresize',
    'onunload', 'open', 'opener', 'opera', 'outerHeight', 'outerWidth', 'pageXOffset', 'pageYOffset', 'parent', 'print',
    'removeEventListener', 'resizeBy', 'resizeTo', 'screen', 'screenLeft', 'screenTop', 'screenX', 'screenY', 'scroll',
    'scrollbars', 'scrollBy', 'scrollTo', 'scrollX', 'scrollY', 'self', 'status', 'statusbar', 'stop', 'toolbar', 'top',
];

const rules = {
    'no-undef': 'error',
    'no-restricted-globals': ['error', ...CONFUSING_GLOBALS],
};

export default [
    {
        files: ['src/**/*.js'],
        languageOptions: {
            ecmaVersion: 'latest',
            sourceType: 'module',
            globals: {...globals.browser, __BUILD_ID__: 'readonly'}, // __BUILD_ID__: Vite's define (vite.config.js)
        },
        rules,
    },
    {
        files: ['test/**/*.js', '*.config.js'],
        languageOptions: {
            ecmaVersion: 'latest',
            sourceType: 'module',
            globals: {...globals.node, ...globals.browser},
        },
        rules,
    },
];
