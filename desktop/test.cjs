const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { randomBytes } = require('node:crypto');
const { startServer } = require('./server.cjs');

module.exports = async function test(directory) {
  const data = fs.mkdtempSync(path.join(os.tmpdir(), 'mag desktop-'));
  const Password = randomBytes(20).toString('hex') + 'Az8';
  const credentials = { Email: 'desktop@example.org', Password, ConfirmPassword: Password };
  let server;
  try {
    for (const first of [true, false]) {
      server = startServer(directory, data);
      const origin = await server.ready;
      assert.equal((await fetch(origin + '/health')).status, 403);
      const jar = new Map();
      async function request(route, status = 200, fields) {
        const headers = {
          'X-Mag-Desktop': server.token,
          Cookie: Array.from(jar, ([key, value]) => key + '=' + value).join('; ')
        };
        const res = await fetch(origin + route, {
          headers, redirect: 'manual',
          method: fields ? 'POST' : 'GET', body: fields && new URLSearchParams(fields)
        });
        for (const line of res.headers.getSetCookie()) {
          const pair = line.split(';')[0];
          jar.set(pair.slice(0, pair.indexOf('=')), pair.slice(pair.indexOf('=') + 1));
        }
        const text = await res.text();
        assert.equal(res.status, status, route + ' HTTP ' + res.status + ' ' + text.slice(0, 180));
        return text;
      }
      function token(html) {
        return { __RequestVerificationToken: html.match(/name="__RequestVerificationToken"[^>]*value="([^"]+)"/)[1] };
      }
      await request('/health/ready');
      await request('/css/site.css');
      if (first) {
        const setup = token(await request('/DesktopSetup'));
        await request('/DesktopSetup', 400, credentials);
        await request('/DesktopSetup', 400, { ...credentials, ...setup, ConfirmPassword: 'wrong' });
        await request('/DesktopSetup', 200, { ...credentials, ...setup });
        await request('/DesktopSetup', 404, { ...credentials, ...setup });
      }
      await request('/DesktopSetup', 302);
      const login = token(await request('/Account/Login'));
      await request('/Account/Login', 200, { ...credentials, ...login });
      assert.match(await request('/'), /Genel bakış/);
      const users = await request('/Users');
      assert.match(users, /class="badge-brand">SuperAdmin<\/span>/);
      assert.equal(users.match(/class="user-email"/g)?.length, 1);
      for (const route of ['Servers', 'Dashboard/FleetSeries', 'Costs', 'Plugins', 'Settings', 'AuditLogs', 'BackupJobs', 'Projects', 'ManagedServices']) {
        await request('/' + route);
      }
      await server.stop();
      assert.equal(await server.exited, 0);
      server = null;
    }
    fs.unlinkSync(path.join(data, 'master.key'));
    assert.throws(() => startServer(directory, data), /anahtarı eksik/);
    console.log('İlk kurulum, oturum koruması, giriş, sayfalar ve yeniden başlatma başarılı.');
  } catch (error) {
    const logs = path.join(data, 'logs');
    for (const file of fs.existsSync(logs) ? fs.readdirSync(logs) : []) {
      console.error(fs.readFileSync(path.join(logs, file), 'utf8').slice(-2800));
    }
    throw error;
  } finally {
    if (server) await server.stop();
    fs.rmSync(data, { recursive: true, force: true });
  }
};
