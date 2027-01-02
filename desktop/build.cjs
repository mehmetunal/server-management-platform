const { execFileSync } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');
const { Arch, Platform, build } = require('electron-builder');

process.chdir(__dirname);
const hosts = { darwin: 'osx', win32: 'win', linux: 'linux' };
const mode = process.argv[2];
const native = hosts[process.platform] + '-' + process.arch;
const rid = process.argv[3] || native;
if (!/^(osx|win|linux)-(arm64|x64)$/.test(rid) || (!['dist', 'pack'].includes(mode) && rid !== native)) {
  throw new Error('Geçersiz hedef: ' + rid);
}
const [os, arch] = rid.split('-');
const platform = { osx: Platform.MAC, win: Platform.WINDOWS, linux: Platform.LINUX }[os];
const output = path.resolve('server', rid);
const web = '../src/ServerManager.Web';
const icon = 'icon.png';

// electron-builder 26.18 Windows'ta makensis'i makensis.cmd üzerinden çalıştırır; güncel cross-spawn bu yolda iç tırnakları
// bozar ve kurulum dosyası üretilemez. Resmi düzeltmedeki gibi makensis.exe doğrudan çağrılır:
// https://github.com/electron-userland/electron-builder/pull/10725 — bu düzeltmeyi içeren sürüme geçince silinebilir.
if (process.platform === 'win32') {
  const windows = require('app-builder-lib/out/toolsets/windows.js');
  const original = windows.getMakeNsisPath;
  windows.getMakeNsisPath = async (...args) => {
    const makensis = await original(...args);
    if (path.basename(makensis.path) !== 'makensis.cmd') return makensis;
    const NSISDIR = path.join(path.dirname(makensis.path), 'windows');
    return { path: path.join(NSISDIR, 'Bin', 'makensis.exe'), env: { NSISDIR } };
  };
}

function publish() {
  fs.rmSync(output, { recursive: true, force: true });
  fs.copyFileSync(web + '/wwwroot/images/mag-mark.png', icon);
  execFileSync('dotnet', [
    'publish', web, '--disable-build-servers', '-m:2', '-c', 'Release', '-r', rid, '--self-contained', 'true', '-o', output
  ], { stdio: 'inherit' });
}

async function run() {
  if (mode !== 'pack') publish();
  for (const file of ['ServerManager.Web' + (os === 'win' ? '.exe' : ''), 'wwwroot/css/site.css', 'Plugins/Git.GitHub/plugin.json']) {
    fs.accessSync(path.join(output, file));
  }
  if (mode === 'test') {
    await require('./test.cjs')(output);
    return;
  }
  if (mode === 'start') {
    execFileSync(require('electron'), ['.'], {
      stdio: 'inherit', env: { ...process.env, MAG_DEV_RID: rid }
    });
    return;
  }
  await build({
    targets: platform.createTarget(null, Arch[arch]),
    publish: 'never',
    config: {
      appId: 'com.mehmetunal.magservermanager',
      toolsets: { nsis: '1.2.1', appimage: '1.0.3' },
      compression: 'normal',
      artifactName: 'Mag-Server-Manager-${version}-${os}-${arch}.${ext}',
      files: ['main.cjs', 'server.cjs', 'tabs.cjs', 'bar.cjs', 'loading.html', icon],
      extraResources: [{
        from: output, to: 'server',
        filter: ['**/*', '!**/*.pdb', '!appsettings.*.json', '!App_Data/**', '!logs/**', '!TestConn.*', '!clidriver/**', '!**/*.local.json']
      }],
      mac: { target: ['dmg'], icon, category: 'public.app-category.developer-tools', identity: '-' },
      win: { target: ['nsis'], icon },
      nsis: { oneClick: false, perMachine: false, createDesktopShortcut: true, installerLanguages: ['tr_TR', 'en_US'] },
      linux: {
        target: process.platform === 'linux' ? ['deb', 'rpm', 'AppImage'] : ['deb', 'AppImage'], icon, category: 'Development',
        maintainer: 'Mag Server Manager <mehmetunal@users.noreply.github.com>'
      },
      deb: { depends: [
        'libgtk-3-0', 'libnotify4', 'libnss3', 'libxss1', 'libxtst6', 'xdg-utils', 'libatspi2.0-0', 'libuuid1', 'libsecret-1-0',
        'libasound2', 'libgbm1', 'libssl3', 'libicu78 | libicu76 | libicu74 | libicu72 | libicu70', 'zlib1g', 'tzdata', 'ca-certificates'
      ] },
      rpm: { depends: [
        'gtk3', 'libnotify', 'nss', 'libXScrnSaver', 'libXtst', 'xdg-utils', 'at-spi2-core', 'libuuid', 'libsecret',
        'alsa-lib', 'mesa-libgbm', 'openssl-libs', 'libicu', 'zlib', 'tzdata', 'ca-certificates'
      ] }
    }
  });
}

run().catch(error => {
  console.error(error);
  // electron-builder'ın çıkış kancası kodu 0'a çevirir; hata CI'da başarılı görünmesin diye çıkışta yeniden ayarlanır.
  process.on('exit', () => { process.exitCode = 1; });
});
