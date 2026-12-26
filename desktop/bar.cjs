// Bu preload yalnızca paket içindeki yerel araç çubuğunda çalışır.
const { ipcRenderer } = require('electron');

window.addEventListener('DOMContentLoaded', () => {
  const list = document.querySelector('#tabs');
  const buttons = document.querySelectorAll('[data-command]');
  for (const button of buttons) {
    button.onclick = () => ipcRenderer.send('tab', button.dataset.command);
  }
  list.addEventListener('wheel', event => {
    if (Math.abs(event.deltaY) > Math.abs(event.deltaX)) list.scrollLeft += event.deltaY;
  });
  let previous;
  ipcRenderer.on('tabs', (_event, { tabs, active, back, forward }) => {
    document.querySelector('main').hidden = true;
    document.querySelector('nav').hidden = false;
    document.querySelector('[data-command=back]').disabled = !back;
    document.querySelector('[data-command=forward]').disabled = !forward;
    const elements = new Map(Array.from(list.children, item => [Number(item.dataset.id), item]));
    for (const { id, label, external } of tabs) {
      let item = elements.get(id);
      if (!item) {
        item = document.querySelector('template').content.firstElementChild.cloneNode(true);
        item.dataset.id = id;
        item.querySelector('.select').onclick = () => ipcRenderer.send('tab', 'select', id);
        const close = () => ipcRenderer.send('tab', 'close', id);
        item.querySelector('.close').onclick = close;
        item.onauxclick = event => { if (event.button === 1) close(); };
        list.append(item);
      }
      elements.delete(id);
      item.classList.toggle('active', id === active);
      item.classList.toggle('external', external);
      item.querySelector('.select').setAttribute('aria-selected', String(id === active));
      item.querySelector('.label').textContent = label;
      item.querySelector('.close').setAttribute('aria-label', label + ' sekmesini kapat');
      item.title = external ? 'Dış site · ' + label : label;
    }
    for (const item of elements.values()) item.remove();
    if (active !== previous) list.querySelector('.active')?.scrollIntoView({ inline: 'nearest' });
    previous = active;
  });
});
