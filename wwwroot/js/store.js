// Comportamiento común de la tienda: tema, avisos y agregar al carrito.
(() => {
  const root = document.documentElement;
  const themeButton = document.getElementById('darkModeToggle');

  function setTheme(dark, save) {
    root.dataset.bsTheme = dark ? 'dark' : 'light';
    document.body.classList.toggle('dark-mode', dark);
    if (themeButton) {
      themeButton.firstElementChild.className = dark ? 'fas fa-sun' : 'fas fa-moon';
      themeButton.setAttribute('aria-label', dark ? 'Usar tema claro' : 'Usar tema oscuro');
    }
    if (save) try { localStorage.setItem('darkMode', dark ? '1' : '0'); } catch { /* sin almacenamiento */ }
  }
  setTheme(root.dataset.bsTheme === 'dark', false);
  themeButton?.addEventListener('click', () => setTheme(root.dataset.bsTheme !== 'dark', true));

  let hideTimer;
  function notify(text, { error = false, link = null } = {}) {
    const note = document.getElementById('note');
    note.textContent = text;
    if (link) {
      const a = document.createElement('a');
      a.href = link.url; a.textContent = link.text;
      note.append(a);
    }
    note.className = 'note on' + (error ? ' bad' : '');
    clearTimeout(hideTimer);
    hideTimer = setTimeout(() => note.classList.remove('on'), 4500);
  }

  function setCartCount(count) {
    const badge = document.getElementById('cartCount');
    if (!badge) return;
    badge.textContent = count;
    badge.hidden = !count;
  }

  async function postJson(url, body) {
    const response = await fetch(url, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body)
    });
    const data = await response.json().catch(() => ({}));
    if (!response.ok) throw new Error(data.message || data.error ||
      (response.status === 429 ? 'Vas muy rápido. Espera unos segundos e intenta de nuevo.' : 'No pudimos completar la acción. Intenta de nuevo.'));
    return data;
  }

  async function addToCart(id, button) {
    if (button) button.disabled = true;
    try {
      const result = await postJson('/api/cart/add', { id });
      setCartCount(result.cartCount);
      notify(result.message, { link: { text: 'Ver carrito', url: '/LittleCar' } });
      return true;
    } catch (error) {
      notify(error instanceof TypeError ? 'Sin conexión con la tienda. Revisa tu internet.' : error.message, { error: true });
      return false;
    } finally {
      if (button) button.disabled = false;
    }
  }

  document.addEventListener('click', event => {
    const button = event.target.closest('[data-add]');
    if (button) addToCart(Number(button.dataset.add), button);
  });

  window.Store = { notify, setCartCount, postJson, addToCart };
})();
