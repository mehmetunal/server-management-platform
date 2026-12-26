const { Menu, WebContentsView, clipboard, dialog, session } = require('electron');

const barHeight = 42;
const webUrl = url => ['https:', 'http:'].includes(url.protocol);

class Tabs {
  constructor(win, origin, token) {
    this.win = win;
    this.origin = origin;
    this.items = [];

    // Sadece yerel panel oturumuna anahtar eklenir. Dış sekmeler çerezleri de paylaşmaz.
    this.panel = session.defaultSession;
    this.external = session.fromPartition('external');
    for (const ses of [this.panel, this.external]) {
      ses.setPermissionRequestHandler((_contents, _permission, answer) => answer(false));
      ses.setPermissionCheckHandler(() => false);
    }
    const socket = origin.replace('http:', 'ws:');
    this.panel.webRequest.onBeforeSendHeaders(({ url, requestHeaders }, done) => {
      const dest = new URL(url).origin;
      if (dest !== origin && dest !== socket) return done({ cancel: true });
      requestHeaders['X-Mag-Desktop'] = token;
      done({ requestHeaders });
    });
    this.external.webRequest.onBeforeRequest(({ url }, done) => {
      const dest = new URL(url);
      done({ cancel: dest.origin === origin || dest.origin === socket || dest.protocol === 'file:' });
    });

    // Yalnızca yerel sekme çubuğunun ana çerçevesinden komut kabul edilir.
    win.webContents.ipc.on('tab', (event, action, id) => {
      if (event.senderFrame !== win.webContents.mainFrame) return;
      const tab = this.items.find(item => item.id === id);
      if (action === 'select' && tab) this.select(tab);
      if (action === 'close' && tab) this.close(tab);
      if (action === 'new') this.newTab();
      if (action === 'back') this.back();
      if (action === 'forward') this.forward();
      if (action === 'reload') this.active?.page.reload();
    });
    win.on('resize', () => this.layout());
    win.on('closed', () => {
      for (const { page } of this.items.splice(0)) {
        if (!page.isDestroyed()) page.close();
      }
    });
  }

  layout() {
    if (!this.active || this.win.isDestroyed()) return;
    const [width, height] = this.win.getContentSize();
    this.active.view.setBounds({ x: 0, y: barHeight, width, height: Math.max(0, height - barHeight) });
  }

  update() {
    if (!this.active || this.win.isDestroyed() || this.active.page.isDestroyed()) return;
    const history = this.active.page.navigationHistory;
    this.win.webContents.send('tabs', {
      active: this.active.id, back: history.canGoBack(), forward: history.canGoForward(),
      tabs: this.items.map(({ id, label, external }) => ({ id, label, external }))
    });
  }

  select(tab) {
    if (this.active !== tab) this.active?.view.setVisible(false);
    this.active = tab;
    this.layout();
    tab.view.setVisible(true);
    tab.page.focus();
    this.update();
  }

  cycle(step) {
    const index = this.items.indexOf(this.active);
    if (index >= 0) this.select(this.items[(index + step + this.items.length) % this.items.length]);
  }

  back() { this.active?.page.navigationHistory.goBack(); }
  forward() { this.active?.page.navigationHistory.goForward(); }
  newTab() { this.open(this.origin + '/DesktopSetup'); }

  close(tab = this.active) {
    if (!tab) return;
    if (this.items.length === 1) return this.win.close();
    tab.page.close({ waitForBeforeUnload: true });
  }

  remove(tab) {
    const index = this.items.indexOf(tab);
    if (index < 0 || this.win.isDestroyed()) return;
    this.items.splice(index, 1);
    this.win.contentView.removeChildView(tab.view);
    if (!this.items.length) return this.win.close();
    if (this.active === tab) this.select(this.items[Math.min(index, this.items.length - 1)]);
    else this.update();
  }

  async openLink(source, href, background = false) {
    const url = URL.parse(href);
    if (!url || !webUrl(url) || url.username || url.password) return;
    if (url.origin !== this.origin) {
      const { response } = await dialog.showMessageBox(this.win, {
        type: 'question', message: 'Dış siteyi ayrı bir sekmede açmak istiyor musunuz?',
        detail: url.href, buttons: ['İptal', 'Sekmede aç'], cancelId: 0, defaultId: 0
      });
      if (response !== 1) return;
    } else if (source.external) return;
    if (!this.win.isDestroyed() && !source.page.isDestroyed()) this.open(url.href, background);
  }

  contextMenu(tab, { linkURL, isEditable, selectionText }) {
    const entries = [];
    const link = URL.parse(linkURL);
    if (link && webUrl(link) && !(tab.external && link.origin === this.origin)) {
      entries.push(
        { label: 'Yeni sekmede aç', click: () => this.openLink(tab, link.href) },
        { label: 'Bağlantıyı kopyala', click: () => clipboard.writeText(link.href) }
      );
    }
    if (isEditable) entries.push({ role: 'cut' }, { role: 'copy' }, { role: 'paste' }, { role: 'selectAll' });
    else if (selectionText) entries.push({ role: 'copy' });
    if (entries.length) Menu.buildFromTemplate(entries).popup({ window: this.win });
  }

  open(href, background = false) {
    const url = new URL(href);
    const external = url.origin !== this.origin;
    const view = new WebContentsView({ webPreferences: {
      session: external ? this.external : this.panel,
      contextIsolation: true, sandbox: true, nodeIntegration: false, devTools: false
    } });
    const page = view.webContents;
    const tab = { view, page, id: page.id, external, label: external ? url.host : 'Yükleniyor…' };
    this.items.push(tab);
    view.setBackgroundColor('#0a0a0a');
    view.setVisible(false);
    this.win.contentView.addChildView(view);
    page.once('destroyed', () => this.remove(tab));
    page.on('will-prevent-unload', event => {
      if (dialog.showMessageBoxSync(this.win, {
        message: 'Kaydedilmemiş değişikliklerden vazgeçilsin mi?',
        buttons: ['Kal', 'Vazgeç'], defaultId: 0, cancelId: 0
      }) === 1) event.preventDefault();
    });
    page.on('context-menu', (_event, params) => this.contextMenu(tab, params));
    page.setWindowOpenHandler(({ url, disposition }) => {
      this.openLink(tab, url, disposition === 'background-tab');
      return { action: 'deny' };
    });
    const guard = event => {
      const target = new URL(event.url);
      if (!webUrl(target) || (target.origin === this.origin) === external) event.preventDefault();
    };
    page.on('will-navigate', guard);
    page.on('will-redirect', guard);
    page.on('page-title-updated', (_event, title) => {
      if (!external) tab.label = title.replace(/ · Mag Server Manager$/, '') || 'Panel';
      this.update();
    });
    page.on('did-navigate', () => {
      const current = new URL(page.getURL());
      if (external) tab.label = current.host;
      this.update();
    });
    page.on('did-navigate-in-page', () => this.update());
    page.on('did-finish-load', () => {
      if (!external && new URL(page.getURL()).pathname.toLowerCase() === '/account/login') {
        // Çıkıştan sonra diğer sekmelerde önceki kullanıcının sayfaları görünmesin.
        this.select(tab);
        for (const other of [...this.items]) {
          if (other !== tab && !other.page.isDestroyed()) other.page.close();
        }
      }
      this.update();
    });
    if (!background || !this.active) this.select(tab);
    else this.update();
    page.loadURL(url.href).catch(error => {
      if (page.isDestroyed() || error.code === 'ERR_ABORTED') return;
      tab.label = external ? url.host : 'Sayfa açılamadı';
      this.update();
      if (this.active === tab) dialog.showErrorBox('Sayfa açılamadı', error.message);
    });
  }
}

module.exports = { Tabs };
