// Panel de Hipo, el asistente de compra. Todo texto entra con textContent: nunca se interpreta como HTML.
(() => {
  const panel = document.getElementById('hipo');
  if (!panel) return;
  const opener = document.getElementById('hipoOpen');
  const log = document.getElementById('hipoLog');
  const form = document.getElementById('hipoForm');
  const input = form.elements.message;
  const KEY = 'hipoChat';
  let busy = false;

  let history = [];
  try { history = JSON.parse(sessionStorage.getItem(KEY)) || []; } catch { history = []; }
  const save = () => { try { sessionStorage.setItem(KEY, JSON.stringify(history.slice(-30))); } catch { /* sin almacenamiento */ } };

  const el = (tag, className, text) => {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text) node.textContent = text;
    return node;
  };
  // Solo rutas internas o WhatsApp.
  const safeUrl = url => /^\/(?!\/)/.test(url) || url.startsWith('https://wa.me/') ? url : '#';

  function photo(product) {
    const box = el('div', 'photo' + (product.image ? '' : ' none'));
    if (product.image) {
      const img = el('img'); img.src = safeUrl(product.image); img.alt = ''; img.loading = 'lazy';
      box.append(img);
    } else box.append(el('i', 'fas fa-microchip'));
    return box;
  }

  function productCard(product) {
    const card = el('div', 'hp');
    const link = el('a', '', product.name); link.href = safeUrl(product.url);
    const row = el('div', 'row2');
    row.append(el('span', 'price', product.priceText));
    const add = el('button', 'btn btn-primary btn-sm', 'Agregar');
    add.type = 'button'; add.dataset.add = product.id; add.disabled = !product.available;
    add.setAttribute('aria-label', 'Agregar ' + product.name);
    row.append(add);
    card.append(photo(product), link, el('small', '', product.reason), row);
    if (product.advice) card.append(el('p', 'advice', product.advice));
    return card;
  }

  function render(entry, isLast) {
    if (entry.role === 'me') { log.append(el('div', 'msg me', entry.text)); return; }
    if (entry.role === 'ai') { log.insertBefore(el('div', 'msg ai', entry.text), log.querySelector('.hipo-chips')); return; }
    log.append(el('div', 'msg bot', entry.text));
    (entry.products || []).forEach(p => log.append(productCard(p)));
    if (entry.link) {
      const a = el('a', 'btn btn-primary btn-sm align-self-start', entry.link.text);
      a.href = safeUrl(entry.link.url);
      if (a.href.startsWith('https://wa.me/')) { a.target = '_blank'; a.rel = 'noopener'; }
      log.append(a);
    }
    if (isLast && entry.chips?.length) {
      const chips = el('div', 'hipo-chips');
      entry.chips.forEach(text => {
        const b = el('button', '', text); b.type = 'button';
        b.addEventListener('click', () => send(text));
        chips.append(b);
      });
      log.append(chips);
    }
  }
  const toEnd = () => { log.scrollTop = log.scrollHeight; };

  function push(entry) {
    log.querySelectorAll('.hipo-chips').forEach(c => c.remove());
    history.push(entry); save();
    const first = log.children.length;
    render(entry, true);
    // Deja a la vista el comienzo de la respuesta, no el final de la lista.
    if (entry.products?.length) log.scrollTop = log.children[first].offsetTop - log.offsetTop - 12;
    else toEnd();
  }

  function welcome() {
    push({
      role: 'bot',
      text: 'Hola, soy Hipo. Dime para qué necesitas el equipo y cuánto quieres gastar, y te muestro lo que hay disponible.',
      chips: ['Portátil para estudiar', 'Portátil para jugar hasta 4 millones', 'Arma un PC gamer', 'Monitor']
    });
  }

  async function explain(message) {
    const bubble = el('div', 'msg ai wait', 'Preparando un comentario…');
    const chips = log.querySelector('.hipo-chips');
    log.insertBefore(bubble, chips);
    let text = '';
    try {
      const response = await fetch('/api/assistant/explain', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ message })
      });
      if (response.status === 200) {
        const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
        for (let part; !(part = await reader.read()).done;) {
          text += part.value;
          bubble.classList.remove('wait');
          bubble.textContent = text;
        }
      }
    } catch { /* el comentario es opcional: los productos ya están en pantalla */ }
    if (!text.trim()) { bubble.remove(); return; }
    const answer = history.findLastIndex(e => e.role === 'bot' && e.explains === message);
    history.splice(answer + 1, 0, { role: 'ai', text });
    save();
  }

  async function send(message) {
    message = message.trim();
    if (!message || busy) return;
    busy = true;
    push({ role: 'me', text: message });
    const waiting = el('div', 'msg bot wait', 'Buscando…');
    log.append(waiting); toEnd();
    try {
      const reply = await Store.postJson('/api/assistant/chat', { message });
      waiting.remove();
      push({ role: 'bot', text: reply.reply, products: reply.products, chips: reply.chips, link: reply.link, explains: message });
      Store.setCartCount(reply.cartCount);
      if (reply.canExplain) explain(message);
    } catch (error) {
      waiting.remove();
      push({ role: 'bot', text: error instanceof TypeError ? 'No pude conectarme con la tienda. Revisa tu internet e intenta de nuevo.' : error.message, chips: [message] });
    } finally { busy = false; }
  }

  function open(message) {
    panel.hidden = false; opener.hidden = true;
    opener.setAttribute('aria-expanded', 'true');
    if (!history.length && !message) welcome();
    if (message) send(message); else toEnd();
    input.focus({ preventScroll: true });
  }
  function close() {
    panel.hidden = true; opener.hidden = false;
    opener.setAttribute('aria-expanded', 'false');
    opener.focus();
  }

  history.forEach((entry, i) => render(entry, i === history.length - 1 || (i === history.length - 2 && history[i + 1].role === 'ai')));
  // La conversación se conserva al navegar, pero el panel no se reabre solo para no tapar la página.
  if (history.length) opener.lastChild.textContent = 'Seguir con Hipo';

  opener.addEventListener('click', () => open());
  document.getElementById('hipoClose').addEventListener('click', close);
  document.getElementById('hipoReset').addEventListener('click', () => {
    if (busy) return;
    history = []; log.replaceChildren(); save();
    Store.postJson('/api/assistant/chat', { message: 'empezar de nuevo' }).catch(() => {});
    welcome();
  });
  panel.addEventListener('keydown', e => { if (e.key === 'Escape') close(); });
  form.addEventListener('submit', e => { e.preventDefault(); const text = input.value; input.value = ''; send(text); });

  document.addEventListener('click', e => { const b = e.target.closest('[data-ask]'); if (b) open(b.dataset.ask); });
  document.getElementById('heroAsk')?.addEventListener('submit', e => {
    e.preventDefault();
    open(e.target.elements.q.value.trim() || undefined);
  });
})();
