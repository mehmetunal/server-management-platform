const { app, BrowserWindow, Menu, dialog, shell } = require('electron');
const path = require('node:path');
const { startServer } = require('./server.cjs');

const { Tabs } = require('./tabs.cjs');

const title = 'Mag Server Manager';
const data = path.join(app.getPath('userData'), 'data');
let mainWindow;
let server;
let quitting = false;

function fail(message) {
  if (quitting) return;
  dialog.showErrorBox(title, `${message}\n\nVeri ve günlük klasörü\n${data}`);
  app.quit();
}

function restore() {
  if (!mainWindow || mainWindow.isDestroyed()) return;
  if (mainWindow.isMinimized()) mainWindow.restore();
  mainWindow.show();
  mainWindow.focus();
}

let tabs;
function createWindow() {
  const win = new BrowserWindow({
    title, width: 1400, height: 900, minWidth: 800, minHeight: 570,
    backgroundColor: '#0b1120', autoHideMenuBar: true,
    webPreferences: {
      partition: 'toolbar', preload: path.join(__dirname, 'bar.cjs'),
      contextIsolation: true, sandbox: true, nodeIntegration: false, devTools: !app.isPackaged
    }
  });
  win.webContents.on('will-navigate', event => event.preventDefault());
  win.webContents.setWindowOpenHandler(() => ({ action: 'deny' }));
  return win;
}

function zoom(delta) {
  const page = tabs?.active?.page;
  if (page) page.zoomLevel = delta ? Math.max(-4, Math.min(5, page.zoomLevel + delta)) : 0;
}

async function launch() {
  Menu.setApplicationMenu(Menu.buildFromTemplate([
    ...(process.platform === 'darwin' ? [{ role: 'appMenu' }] : []),
    { label: 'Dosya', submenu: [
      { label: 'Veri klasörünü aç', click: () => shell.openPath(data) },
      { label: 'Yeni sekme', accelerator: 'CmdOrCtrl+T', click: () => tabs?.newTab() },
      { label: 'Sekmeyi kapat', accelerator: 'CmdOrCtrl+W', click: () => tabs?.close() },
      { label: 'Pencereyi kapat', accelerator: 'CmdOrCtrl+Shift+W', click: () => mainWindow?.close() },
      { label: 'Çıkış', role: 'quit' }
    ] },
    { label: 'Düzenle', submenu: ['undo', 'redo', 'cut', 'copy', 'paste', 'selectAll'].map(role => ({ role })) },
    { label: 'Görünüm', submenu: [
      { label: 'Geri', accelerator: 'Alt+Left', click: () => tabs?.back() },
      { label: 'İleri', accelerator: 'Alt+Right', click: () => tabs?.forward() },
      { label: 'Yenile', accelerator: 'CmdOrCtrl+R', click: () => tabs?.active?.page.reload() },
      { label: 'Sonraki sekme', accelerator: 'Ctrl+Tab', click: () => tabs?.cycle(1) },
      { label: 'Önceki sekme', accelerator: 'Ctrl+Shift+Tab', click: () => tabs?.cycle(-1) },
      { label: 'Gerçek boyut', accelerator: 'CmdOrCtrl+0', click: () => zoom(0) },
      { label: 'Yakınlaştır', accelerator: 'CmdOrCtrl+Plus', click: () => zoom(1) },
      { label: 'Uzaklaştır', accelerator: 'CmdOrCtrl+-', click: () => zoom(-1) },
      { role: 'togglefullscreen' }
    ] }
  ]));
  mainWindow = createWindow();
  mainWindow.on('closed', () => { if (!quitting) app.quit(); });
  await mainWindow.loadFile(path.join(__dirname, 'loading.html'));
  if (quitting) return;

  const directory = app.isPackaged ? path.join(process.resourcesPath, 'server')
    : path.join(__dirname, 'server', process.env.MAG_DEV_RID);
  server = startServer(directory, data);
  const origin = await server.ready;
  server.exited.then(() => fail('Yerel sunucu beklenmedik biçimde kapandı.'));
  if (quitting) return;

  tabs = new Tabs(mainWindow, origin, server.token);
  tabs.newTab();
}

if (!app.requestSingleInstanceLock()) {
  app.quit();
} else {
  app.on('second-instance', restore);
  app.on('activate', restore);
  app.on('before-quit', event => {
    if (!server) {
      quitting = true;
      return;
    }
    event.preventDefault();
    if (quitting) return;
    quitting = true;
    server.stop().finally(() => {
      server = null;
      app.quit();
    });
  });
  app.whenReady().then(launch).catch(error => fail(error.message));
}
