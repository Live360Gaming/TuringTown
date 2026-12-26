import { defineConfig } from 'vite';

// Each build gets an id. It is compiled into the game and written to version.json, so a page that loaded an old build
// can tell (see src/core/version.js).
const buildId = Date.now().toString(36);

export default defineConfig({
    // Uses relative paths so assets load properly under /game/
    base: './',
    define: {__BUILD_ID__: JSON.stringify(buildId)},
    plugins: [{
        name: 'build-id',
        generateBundle() {
            this.emitFile({type: 'asset', fileName: 'version.json', source: JSON.stringify({build: buildId})});
        },
    }],
    build: {
        // Outputs directly into the ASP.NET Core wwwroot/game folder
        outDir: '../wwwroot',
        // Clears old hashed JS/asset files on each build (also suppresses Vite's outside-root warning)
        emptyOutDir: true,
        // The browsers Vite 5 built for. Vite's newer default needs iOS 16.4, which would shut out older phones at a party.
        target: ['es2020', 'edge88', 'firefox78', 'chrome87', 'safari14'],
        rolldownOptions: {
            output: {
                // The libraries in chunks of their own: their hash only changes when they are upgraded, so a deploy does not
                // make every phone download Phaser again (the server keeps hashed files for a year, see Program.cs).
                codeSplitting: {
                    groups: [
                        {name: 'phaser', test: /[\\/]node_modules[\\/]phaser[\\/]/},
                        {name: 'signalr', test: /[\\/]node_modules[\\/]@microsoft[\\/]signalr[\\/]/},
                    ],
                },
            },
        },
        // Phaser alone is over 1 MB minified; it is one cached file, not a sign of a bloated bundle.
        chunkSizeWarningLimit: 1500,
    }
});
