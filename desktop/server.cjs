const fs = require('node:fs');
const path = require('node:path');
const { randomBytes } = require('node:crypto');
const { spawn } = require('node:child_process');
const { createInterface } = require('node:readline');

function masterKey(directory) {
  const file = path.join(directory, 'master.key');
  if (!fs.existsSync(file)) {
    if (fs.existsSync(path.join(directory, 'mag.db'))) {
      throw new Error('Veritabanının anahtarı eksik. Yedekteki master.key dosyasını geri yükleyin.');
    }
    fs.writeFileSync(file, randomBytes(32), { flag: 'wx', mode: 0o600 });
  }
  const key = fs.readFileSync(file);
  if (key.length !== 32) throw new Error('master.key dosyası geçersiz.');
  return key.toString('base64');
}

function startServer(directory, data) {
  fs.mkdirSync(data, { recursive: true, mode: 0o700 });
  const key = masterKey(data);
  const token = randomBytes(32).toString('hex');
  const executable = process.platform === 'win32' ? 'ServerManager.Web.exe' : 'ServerManager.Web';
  const child = spawn(path.join(directory, executable), ['--desktop'], {
    cwd: data, windowsHide: true, stdio: ['pipe', 'pipe', 'pipe']
  });
  const exited = new Promise(resolve => child.once('close', resolve));
  const ready = new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error('Başlatma zaman aşımına uğradı.')), 90000);
    const lines = createInterface({ input: child.stdout });
    lines.on('line', line => {
      const match = /^MAG_READY (http:\/\/127\.0\.0\.1:\d+)$/.exec(line);
      if (!match) return;
      clearTimeout(timer);
      resolve(match[1]);
    });
    child.on('error', reject);
    child.stdin.on('error', reject);
    child.stderr.on('data', chunk => console.error(chunk.toString()));
    exited.then(code => {
      clearTimeout(timer);
      reject(new Error(`Yerel sunucu kapandı (kod ${code}).`));
    });
    child.stdin.write(`${token}\n${key}\n`);
  });

  async function stop() {
    child.stdin.end();
    const timer = setTimeout(() => child.kill('SIGKILL'), 12000);
    await exited;
    clearTimeout(timer);
  }

  return { ready, token, exited, stop };
}

module.exports = { startServer };
