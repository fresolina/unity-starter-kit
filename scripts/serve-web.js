// Serves a web build on localhost, as GitHub Pages would: plain files, no Content-Encoding for the compressed ones.
// Usage: node serve-web.js <folder> [port]
const http = require('http');
const fs = require('fs');
const path = require('path');

const root = path.resolve(process.argv[2] || '.');
const port = Number(process.argv[3] || 8080);
const types = {
    '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.wasm': 'application/wasm', '.png': 'image/png',
    '.ico': 'image/x-icon', '.json': 'application/json', '.svg': 'image/svg+xml',
};

http.createServer((request, response) => {
    const relative = decodeURIComponent(request.url.split('?')[0]);
    let file = path.join(root, relative);
    if (file !== root && !file.startsWith(root + path.sep)) {
        response.writeHead(403).end();
        return;
    }
    if (fs.existsSync(file) && fs.statSync(file).isDirectory()) file = path.join(file, 'index.html');
    if (!fs.existsSync(file)) {
        response.writeHead(404).end('Not found');
        return;
    }
    response.writeHead(200, {
        'Content-Type': types[path.extname(file)] || 'application/octet-stream',
        'Content-Length': fs.statSync(file).size,
        'Cache-Control': 'no-store',
    });
    fs.createReadStream(file).pipe(response);
}).listen(port, '127.0.0.1', function () { console.log(`http://localhost:${this.address().port}`); });
