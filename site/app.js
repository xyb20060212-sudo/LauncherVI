(() => {
  const picker = document.getElementById('directory-picker');
  const repo = document.getElementById('repo-choice');
  const launch = document.getElementById('launch-button');
  const settings = document.querySelector('.settings-button');
  const popover = document.getElementById('settings-popover');
  const toast = document.getElementById('toast');
  let toastTimer = 0;
  let folderSelected = false;

  function announce(message) {
    toast.textContent = message;
    toast.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => toast.classList.remove('show'), 2300);
  }

  function animateArrival(element) {
    element.classList.remove('keyboard-arrival');
    void element.offsetWidth;
    element.classList.add('keyboard-arrival');
    setTimeout(() => element.classList.remove('keyboard-arrival'), 320);
  }

  function candidates() {
    return [...document.querySelectorAll('[data-focus-control]:not([disabled])')]
      .filter(element => element.getClientRects().length && getComputedStyle(element).visibility !== 'hidden');
  }

  const axis = {
    ArrowLeft: { x: -1, y: 0 }, ArrowRight: { x: 1, y: 0 },
    ArrowUp: { x: 0, y: -1 }, ArrowDown: { x: 0, y: 1 }
  };

  document.addEventListener('keydown', event => {
    if (event.key === 'Escape' && !popover.hidden) { closeSettings(); return; }
    // Keep native cursor, selection and list navigation inside the focused control.
    if (!popover.hidden || event.defaultPrevented || event.isComposing ||
        event.target.closest?.('input, textarea, select, [contenteditable="true"]')) return;
    const vector = axis[event.key];
    if (!vector) return;
    const items = candidates();
    if (!items.length) return;
    document.body.classList.add('keyboard-mode');
    const active = document.activeElement;
    const current = items.includes(active) ? active : null;
    if (!current) {
      event.preventDefault();
      items[0].focus({ preventScroll: true });
      animateArrival(items[0]);
      return;
    }
    const from = current.getBoundingClientRect();
    const origin = { x: from.left + from.width / 2, y: from.top + from.height / 2 };
    let winner = null;
    let bestScore = Infinity;
    for (const item of items) {
      if (item === current) continue;
      const rect = item.getBoundingClientRect();
      const dx = rect.left + rect.width / 2 - origin.x;
      const dy = rect.top + rect.height / 2 - origin.y;
      const forward = dx * vector.x + dy * vector.y;
      if (forward <= 4) continue;
      const lateral = Math.abs(dx * vector.y - dy * vector.x);
      const score = forward + lateral * 1.75 + (lateral * lateral) / (forward + 1) * .3;
      if (score < bestScore) { bestScore = score; winner = item; }
    }
    if (!winner) return;
    event.preventDefault();
    winner.focus({ preventScroll: true });
    animateArrival(winner);
  });

  document.addEventListener('pointerdown', event => {
    if (event.pointerType === 'mouse') document.body.classList.remove('keyboard-mode');
  });
  document.querySelectorAll('[data-message]').forEach(button => button.addEventListener('click', () => announce(button.dataset.message)));
  document.querySelectorAll('[data-action="pick-folder"]').forEach(button => button.addEventListener('click', () => picker.click()));
  picker.addEventListener('change', () => {
    if (!picker.files || picker.files.length === 0) return;
    const firstPath = picker.files[0].webkitRelativePath || '';
    const folder = firstPath.split('/')[0] || '已选择的游戏目录';
    folderSelected = true;
    document.getElementById('folder-name').textContent = folder;
    document.getElementById('launch-hint').textContent = repo.value ? '纯前端演示' : '请选择游戏仓库';
    updateLaunch();
    announce('目录仅在当前预览中记录，不会读取或修改文件。');
  });
  function updateLaunch() {
    const ready = Boolean(repo.value && folderSelected);
    launch.classList.toggle('is-ready', ready);
    launch.setAttribute('aria-disabled', String(!ready));
    document.getElementById('launch-hint').textContent = ready ? '纯前端演示' : (folderSelected ? '请选择游戏仓库' : '选择目录后继续');
  }
  repo.addEventListener('change', updateLaunch);
  launch.addEventListener('click', () => {
    if (!repo.value || !folderSelected) {
      announce(!repo.value ? '请先选择一个游戏仓库。' : '请先选择游戏目录。');
      return;
    }
    announce('原型预览不会启动游戏，之后可再设计启动流程。');
  });
  document.querySelector('.directory-button').addEventListener('click', () => picker.click());

  let closingTimer;
  function closeSettings(restoreFocus = true) {
    if (popover.hidden || popover.classList.contains('closing')) return;
    settings.setAttribute('aria-expanded', 'false');
    popover.classList.add('closing');
    closingTimer = setTimeout(() => {
      popover.hidden = true;
      popover.classList.remove('closing');
      if (restoreFocus && (document.activeElement === document.body || popover.contains(document.activeElement))) {
        settings.focus({ preventScroll: true });
      }
    }, 170);
  }
  settings.addEventListener('click', () => {
    if (popover.hidden || popover.classList.contains('closing')) {
      clearTimeout(closingTimer);
      popover.classList.remove('closing');
      popover.hidden = false;
      settings.setAttribute('aria-expanded', 'true');
      requestAnimationFrame(() => {
        if (settings.getAttribute('aria-expanded') === 'true') {
          popover.querySelector('.popover-close').focus({ preventScroll: true });
        }
      });
    } else closeSettings();
  });
  popover.querySelector('.popover-close').addEventListener('click', () => closeSettings());
  document.addEventListener('pointerdown', event => {
    if (!popover.hidden && !popover.contains(event.target) && !settings.contains(event.target)) closeSettings(false);
  });
  const reduceMotion = popover.querySelector('[role="switch"]');
  reduceMotion.addEventListener('click', () => {
    const enabled = reduceMotion.getAttribute('aria-checked') !== 'true';
    reduceMotion.setAttribute('aria-checked', String(enabled));
    document.body.classList.toggle('reduce-motion', enabled);
  });
  document.querySelectorAll('button[data-page]').forEach(button => button.addEventListener('click', () => announce('这个极简原型暂时只展示启动面板。')));
})();