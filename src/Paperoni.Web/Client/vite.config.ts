import {defineConfig} from 'vite'
import react from '@vitejs/plugin-react'
import {brotliCompressSync, gzipSync} from 'node:zlib'
import {readdirSync, readFileSync, writeFileSync} from 'node:fs'

export default defineConfig({
    plugins: [
        react(),
        {
            name: 'precompress-assets',
            writeBundle({dir}) {
                const assets = dir + '/assets/'
                for (const file of readdirSync(assets)) {
                    if (!/\.(css|js)$/.test(file)) continue
                    const content = readFileSync(assets + file)
                    writeFileSync(assets + file + '.br', brotliCompressSync(content))
                    writeFileSync(assets + file + '.gz', gzipSync(content, {level: 9}))
                }
            },
        },
    ],
    build: {
        rolldownOptions: {
            output: {
                codeSplitting: {groups: [{name: 'vendor', test: /node_modules/}]},
            },
        },
    },
    server: {proxy: {'^/(albums|chat|config|corners|icon\\.svg)(/|$|\\?)': 'http://127.0.0.1:5080'}},
})
