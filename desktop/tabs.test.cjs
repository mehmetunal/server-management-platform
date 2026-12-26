const { app, BrowserWindow, dialog, Menu } = require('electron');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { setTimeout: delay } = require('node:timers/promises');
const { randomBytes } = require('node:crypto');

const data = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'mag-tabs-'));
app.setPath('userData', data);
app.disableHardwareAcceleration();
app.dock?.hide();
app.on('quit', () => fs.rmSync(data, { recursive: true, force: true }));
dialog.showErrorBox = (title, message) => console.error(title, message);
process.env.MAG_DEV_RID = ({ darwin: 'osx', win32: 'win', linux: 'linux' })[process.platform] + '-' + process.arch;
async function until(condition, label) {
  for (let i = 0; i < 900; i++) {
    if (await condition()) return;
    await delay(100);
  }
  throw new Error('Zaman aşımı: ' + label);
}

async function check(win) {
  const bar = code => win.webContents.executeJavaScript(code);
  const pages = () => win.contentView.children.map(view => view.webContents);
  const count = n => until(async () => pages().length === n && await bar('document.querySelectorAll(".tab").length') === n, n + ' sekme');
  const loaded = (page, segment) => until(() => page.getURL().includes(segment) && !page.isLoading(), segment);
  await count(1);
  const first = pages()[0];
  const password = 'Ab1' + randomBytes(12).toString('hex');
  for (const segment of ['/DesktopSetup', '/Account/Login']) {
    await loaded(first, segment);
    await first.executeJavaScript(`
      document.querySelector('#Email').value = 'tabs@example.org';
      for (const field of document.querySelectorAll('[type=password]')) field.value = '${password}';
      document.querySelector('form[data-login-form]').requestSubmit();
    `);
  }
  await until(() => !first.isLoading() && first.getTitle().includes('Genel bakış'), 'giriş');
  await first.loadURL(new URL('/Servers', first.getURL()).href);
  await first.executeJavaScript(`
    document.querySelector('[data-nav-search]').value = 'korunacak';
    document.querySelector('[data-help-link]').click();
  `, true);
  await count(2);
  assert.equal(BrowserWindow.getAllWindows().length, 1);
  const help = pages()[1];
  await loaded(help, '/Guide');
  await until(() => bar('document.querySelector(".active .label").textContent.includes("Kullan")'), 'sekme başlığı');
  assert.ok(await bar('document.querySelector(".tab").clientWidth >= 200'));
  assert.equal(await bar('Number(document.querySelector(".active").dataset.id)'), help.id);
  await bar('document.querySelector(".select").click()');
  await until(() => win.contentView.children[0].getVisible(), 'ilk sekmeye dönüş');
  assert.equal(await first.executeJavaScript("document.querySelector('[data-nav-search]').value"), 'korunacak');
  await bar('document.querySelectorAll(".close")[1].click()');
  await count(1);
  assert.ok(help.isDestroyed());

  const popup = Menu.prototype.popup;
  let item;
  Menu.prototype.popup = function () { item = this.items[0]; };
  try {
    const linkURL = await first.executeJavaScript("document.querySelector('[data-help-link]').href");
    first.emit('context-menu', {}, { linkURL });
    await until(() => item, 'bağlantı menüsü');
    assert.equal(item.label, 'Yeni sekmede aç');
    item.click();
    await count(2);
  } finally {
    Menu.prototype.popup = popup;
  }
  await loaded(pages()[1], '/Guide');
  await bar('document.querySelector("[data-command=new]").click()');
  await count(3);
  await until(() => pages()[2].getTitle().includes('Genel bakış'), 'yeni sekme');
  assert.equal(BrowserWindow.getAllWindows().length, 1);
  const last = pages()[2];
  await bar('document.querySelector(".active .close").click()');
  await count(2);
  assert.ok(last.isDestroyed());
  await until(() => win.contentView.children[1].getVisible(), 'komşu sekme');
  await pages()[1].executeJavaScript(`fetch('/Account/Logout', {method:'POST',
    headers:{RequestVerificationToken:document.querySelector('[name=__RequestVerificationToken]').value}
  }).then(() => location.assign('/Account/Login'))`);
  await count(1);
  assert.ok(first.isDestroyed());
  console.log('Sekme açma, sağ tık, geçiş, form durumu, kapatma ve oturum çıkışı başarılı.');
}

app.once('browser-window-created', (_, win) => {
  win.once('show', () => win.hide());
  check(win).catch(error => {
    console.error(error);
    process.exitCode = 1;
  }).finally(() => app.quit());
});
require('./main.cjs');
