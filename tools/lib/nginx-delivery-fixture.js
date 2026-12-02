'use strict';

// Optional real Nginx front end for delivery checks. It never connects outside
// loopback and only signals the child created here, with its own prefix/pidfile.
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const net = require('node:net');
const http = require('node:http');
const crypto = require('node:crypto');
const { spawn, spawnSync } = require('node:child_process');
const assert = require('node:assert/strict');

const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const hash = bytes => crypto.createHash('sha256').update(bytes).digest('hex');
const slash = value => value.replace(/\\/g, '/');
const closed = child => child.exitCode !== null || child.signalCode !== null;
const waitExit = (child, ms) => closed(child) ? Promise.resolve(true) : Promise.race([
  new Promise(resolve => child.once('exit', () => resolve(true))),
  delay(ms).then(() => false)
]);

module.exports = async function startNginx(backendUrl, readyPath, readyBody) {
  const binary = process.env.WEBGL_NGINX_BINARY;
  if (!binary) return null;
  assert(path.isAbsolute(binary), 'WEBGL_NGINX_BINARY must be absolute');
  const parent = path.resolve(process.env.WEBGL_DELIVERY_REPORT_DIR || os.tmpdir());
  fs.mkdirSync(parent, { recursive: true });
  const prefix = fs.mkdtempSync(path.join(parent, 'nginx-webgl-'));
  for (const name of ['conf', 'logs', 'temp']) fs.mkdirSync(path.join(prefix, name));
  for (const name of ['client', 'proxy']) fs.mkdirSync(path.join(prefix, 'temp', name));
  const sourcePath = path.resolve(__dirname, '../../deploy/nginx/realm-of-ashes.locations.conf');
  const original = fs.readFileSync(sourcePath, 'utf8');
  const publicRoot = slash(path.resolve(__dirname, '../../public'));
  const backend = new URL(backendUrl);
  assert.equal(backend.hostname, '127.0.0.1');
  const productionRoot = '/opt/realm-of-ashes/public';
  const productionUpstream = 'http://127.0.0.1:3000';
  const upstream = 'http://127.0.0.1:' + backend.port;
  const include = original.split(productionRoot).join(publicRoot).split(productionUpstream).join(upstream);
  assert.equal(include.split(publicRoot).join(productionRoot).split(upstream).join(productionUpstream), original);
  fs.writeFileSync(path.join(prefix, 'conf/locations.conf'), include, { flag: 'wx' });
  const reservation = net.createServer();
  await new Promise((resolve, reject) => reservation.once('error', reject).listen(0, '127.0.0.1', resolve));
  const port = reservation.address().port;
  await new Promise(resolve => reservation.close(resolve));
  fs.writeFileSync(path.join(prefix, 'conf/nginx.conf'), [
    'daemon off;', 'master_process off;', 'worker_processes 1;',
    'error_log logs/error.log notice;', 'pid logs/nginx.pid;',
    'events { worker_connections 64; }', 'http {',
    'types { application/javascript js; application/wasm wasm; application/json json; text/html html; }',
    'default_type application/octet-stream;', 'access_log logs/access.log;',
    'client_body_temp_path temp/client;', 'proxy_temp_path temp/proxy;',
    'server { listen 127.0.0.1:' + port + '; server_name localhost; include locations.conf; }', '}'
  ].join('\n') + '\n', { flag: 'wx' });
  const args = ['-p', slash(prefix) + '/', '-c', 'conf/nginx.conf'];
  const syntax = spawnSync(binary, [...args, '-t'], { cwd: prefix, windowsHide: true, encoding: 'utf8', timeout: 10000 });
  fs.writeFileSync(path.join(prefix, 'syntax.json'), JSON.stringify({
    status: syntax.status, stdout: syntax.stdout, stderr: syntax.stderr
  }, null, 2));
  assert.equal(syntax.status, 0, syntax.stderr || String(syntax.error));
  const child = spawn(binary, args, { cwd: prefix, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
  const emergencyStop = () => {
    if (!closed(child)) { try { child.kill('SIGTERM'); } catch (_) { /* exact own child only */ } }
  };
  process.once('exit', emergencyStop);
  const stdout = fs.createWriteStream(path.join(prefix, 'stdout.log'), { flags: 'wx' });
  const stderr = fs.createWriteStream(path.join(prefix, 'stderr.log'), { flags: 'wx' });
  child.stdout.pipe(stdout); child.stderr.pipe(stderr);
  const state = { prefix, port, pid: child.pid, sourceSHA256: hash(Buffer.from(original)),
    binarySHA256: hash(fs.readFileSync(binary)), syntaxPassed: true, closed: false };
  const stop = async () => {
    if (state.closed) return;
    const pidPath = path.join(prefix, 'logs/nginx.pid');
    const pid = fs.existsSync(pidPath) ? fs.readFileSync(pidPath, 'utf8').trim() : '';
    if (!closed(child) && pid === String(child.pid)) {
      const quit = spawnSync(binary, [...args, '-s', 'quit'], {
        cwd: prefix, windowsHide: true, timeout: 3000, encoding: 'utf8'
      });
      state.quitStatus = quit.status;
    }
    if (!await waitExit(child, 500)) {
      // ChildProcess owns the exact created native process handle on Windows.
      child.kill('SIGTERM');
      state.terminatedHeldOwnChild = true;
      assert(await waitExit(child, 3000), 'Own Nginx child did not close');
    }
    state.closed = true; state.exitCode = child.exitCode; state.signal = child.signalCode;
    process.removeListener('exit', emergencyStop);
    const files = dir => fs.readdirSync(dir, { withFileTypes: true }).flatMap(entry =>
      entry.isDirectory() ? files(path.join(dir, entry.name)) : [path.join(dir, entry.name)]);
    state.temporaryBodyFiles = files(path.join(prefix, 'temp'));
    assert.equal(state.temporaryBodyFiles.length, 0, 'Large proxy bodies must not spool to disk');
    assert.equal(fs.readFileSync(sourcePath, 'utf8'), original, 'Source config drifted during check');
    fs.writeFileSync(path.join(prefix, 'closed.json'), JSON.stringify(state, null, 2));
  };
  try {
    const started = Date.now();
    while (Date.now() - started < 5000) {
      assert(!closed(child), 'Own Nginx exited before readiness');
      const pidPath = path.join(prefix, 'logs/nginx.pid');
      const pid = fs.existsSync(pidPath) ? fs.readFileSync(pidPath, 'utf8').trim() : '';
      if (pid) {
        assert.equal(pid, String(child.pid), 'Own prefix must identify the exact created child');
        const response = await new Promise(resolve => {
          const req = http.get({ hostname: '127.0.0.1', port, path: readyPath, timeout: 1000 }, res => {
            const parts = [];
            res.on('data', chunk => parts.push(chunk));
            res.on('end', () => resolve({ status: res.statusCode, body: Buffer.concat(parts) }));
          });
          req.on('timeout', () => req.destroy());
          req.on('error', () => resolve(null));
        });
        if (response?.status === 200 && response.body.equals(readyBody)) {
          return { baseUrl: 'http://127.0.0.1:' + port, state, stop };
        }
      }
      await delay(50);
    }
    throw new Error('Own Nginx readiness timeout');
  } catch (error) { await stop(); throw error; }
};
