/* PromptBuilder: collects feedback notes from any UI component into one prompt to paste into a chat.
 * Standalone (no dependencies). Load with <script src="prompt-builder.js"></script>; exports window.PromptBuilder.
 *
 *   const pb = PromptBuilder.create({ storageKey, getContext, kinds, onItemsChange });
 *   pb.mountBar(barEl, dialogEl);
 *   parent.append(pb.createTriggerButton({ scope: 'section', kind: 'formula', label: 'Block title', where: 'Section', meta: 'x=1' }));
 *   parent.append(pb.renderFeedbackBox({ scope: 'flow', on: 'step', key, label, flow, flowTitle, where }));
 *
 * target = { scope, kind, label, where, meta, ...anything else you want kept }
 *   scope 'flow'    : also on ('flow' | 'step' | 'arrow'), flowTitle
 *   scope 'section' : also sectionTitle; `kind` pre-selects a topic (formula, skill, logic, viz, general)
 * kinds = { kindId: { label, plural, scope?, topics: { topicId: [menuText, t => sentence] } } } (merged over the defaults)
 * getContext() -> { title?, source?, header? } used for the first line of the prompt.
 */
(function (global) {
  'use strict';

  const cap = s => s ? s[0].toUpperCase() + s.slice(1) : s;

  const DEFAULT_KINDS = {
    question: { label: 'Question', plural: 'Questions', scope: 'flow', topics: {
      why: ['Why is it like this?', t => `Why is ${t} built this way?`],
      what: ['What does it do?', t => `What does ${t} do, and when does it run?`],
      game: ['How does it look in the game?', t => `What does ${t} look like in the game?`],
      better: ['Is there a better way?', t => `Is there a better way to do ${t}?`] } },
    change: { label: 'Design change', plural: 'Design changes', scope: 'flow', topics: {
      change: ['Change how it works', t => `Change how ${t} works.`],
      split: ['Split it out on its own', t => `Split ${t} out into its own step or action.`],
      merge: ['Merge it with another step', t => `Merge ${t} with another step.`],
      move: ['Move it elsewhere in the flow', t => `Move ${t} to a different place in the flow.`],
      remove: ['Remove it', t => `Remove ${t}.`] } },
    problem: { label: 'Problem', plural: 'Problems', scope: 'flow', topics: {
      wrong: ['Behaves wrongly', t => `${cap(t)} seems to behave wrongly.`],
      mismatch: ['Chart does not match the code', t => `The chart for ${t} does not match what the code does.`] } },
    chart: { label: 'Chart wording', plural: 'Chart wording', scope: 'flow', topics: {
      unclear: ['Label is unclear', t => `The label of ${t} is hard to understand; reword it.`],
      explain: ['Needs more explanation', t => `Add more explanation to ${t} in the chart.`] } },
    section: { label: 'Section note', plural: 'Section notes', scope: 'section', topics: {
      formula: ['Formül / katsayı değiştir', t => `Change the formula or a coefficient of ${t}.`],
      skill: ['Beceri etkisi ekle', t => `Add a skill effect to ${t}.`],
      logic: ['Mantık hatası', t => `There is a logic error in ${t}.`],
      viz: ['Görselleştirme eksik', t => `The visualization of ${t} is missing something.`],
      general: ['Genel not', t => `General note about ${t}.`] } },
  };

  const CSS = `
.pb-wrap { position: relative; display: inline-block; margin-left: auto; }
.pb-trigger { font: inherit; font-size: 12px; line-height: 1; padding: 4px 8px; border-radius: 12px; cursor: pointer; white-space: nowrap;
  color: var(--muted, #bbb); background: rgba(255,255,255,.06); border: 1px solid var(--line, rgba(255,255,255,.2)); text-transform: none; letter-spacing: 0; }
.pb-trigger:hover, .pb-trigger[aria-expanded="true"] { color: var(--text, #fff); border-color: var(--accent, #ff4fa3); }
.pb-trigger.pb-has::after { content: attr(data-count); margin-left: 5px; color: var(--accent, #ff4fa3); font-weight: 700; }
.pb-trigger.pb-compact { padding: 2px 6px; min-width: 20px; font-size: 12px; font-weight: 700; border-radius: 10px; opacity: .7; flex: none; }
.pb-trigger.pb-compact:hover, .pb-trigger.pb-compact[aria-expanded="true"], .pb-trigger.pb-compact.pb-has { opacity: 1; }
.pb-pop { position: fixed; left: 0; top: 0; z-index: 1000; width: min(300px, 80vw); padding: 10px 12px; text-align: left;
  background: #2b0a3d; color: var(--text, #fff); border: 1px solid var(--accent, #ff4fa3); border-radius: 8px; box-shadow: 0 8px 28px rgba(0,0,0,.55);
  font-size: 13px; font-weight: 400; text-transform: none; letter-spacing: 0; animation: pbPop .16s ease-out; }
.pb-pop[hidden] { display: none; }
.pb-pop select, .pb-pop input[type=text], .pb-pop textarea { box-sizing: border-box; width: 100%; font: inherit; font-size: 13px; color: var(--text, #fff);
  background: rgba(0,0,0,.25); border: 1px solid rgba(255,255,255,.28); border-radius: 4px; padding: 5px 7px; margin-top: 6px; }
.pb-pop select option { background: #2b0a3d; }
.pb-about { color: var(--muted, #bbb); font-size: 12px; overflow-wrap: anywhere; }
.pb-about strong { color: var(--text, #fff); }
.pb-meta { display: block; margin-top: 3px; font: 11px ui-monospace, Consolas, monospace; color: var(--muted, #bbb); overflow-wrap: anywhere; }
.pb-actions { display: flex; gap: 6px; margin-top: 8px; }
@keyframes pbPop { from { opacity: 0; translate: 0 -4px; } }
.pb-bar { position: fixed; left: 50%; bottom: 14px; transform: translateX(-50%); z-index: 20; display: flex; align-items: center; gap: 10px;
  padding: 8px 10px 8px 14px; background: #2b0a3d; color: #fff; border: 1px solid var(--accent, #ff4fa3); border-radius: 8px; font-weight: 600; }
.pb-bar[hidden] { display: none; }
.pb-dialog { width: min(760px, 92vw); max-height: 86vh; background: #1d0a2c; color: var(--text, #fff); border: 1px solid var(--line, #555); border-radius: 10px; padding: 6px 18px 12px; }
.pb-dialog textarea { box-sizing: border-box; width: 100%; font: 13px/1.5 ui-monospace, Consolas, monospace; color: inherit; background: rgba(0,0,0,.25); border: 1px solid rgba(255,255,255,.28); border-radius: 4px; padding: 6px 8px; resize: vertical; }
.pb-dialog .noteRow { display: flex; gap: 8px; align-items: flex-start; padding: 8px 0; border-bottom: 1px solid rgba(255,255,255,.15); }
.pb-dialog .noteBody { flex: 1; min-width: 0; }
.pb-dialog .noteBody small { display: block; opacity: .7; font-size: 12px; }
.pb-dialog .tourBar { display: flex; gap: 8px; margin-top: 10px; }
`;

  let stylesIn = false;
  function injectStyles() {
    if (stylesIn || typeof document === 'undefined') return;
    stylesIn = true;
    const style = document.createElement('style');
    style.setAttribute('data-prompt-builder', '');
    style.textContent = CSS;
    document.head.prepend(style); // first, so the page's own rules win
  }

  function h(tag, props = {}, ...kids) {
    const e = document.createElement(tag);
    for (const [k, v] of Object.entries(props)) {
      if (v == null) continue;
      if (k === 'class') e.className = v; else if (k.startsWith('on')) e.addEventListener(k.slice(2), v); else e.setAttribute(k, v);
    }
    for (const k of kids.flat()) if (k != null) e.append(k);
    return e;
  }
  const icon = name => h('i', { class: 'ph-fill ph-' + name, 'aria-hidden': 'true' });
  const swapIcon = (from, to) => h('span', { class: 'iconSwap' }, icon(from), icon(to));
  function confirmButton(button, done, idle, ms) {
    clearTimeout(button.confirmTimer);
    button.classList.remove('confirmed');
    void button.offsetWidth;
    button.classList.add('confirmed');
    button.lastChild.textContent = done;
    button.confirmTimer = setTimeout(() => { button.classList.remove('confirmed'); button.lastChild.textContent = idle; }, ms);
  }

  // A button that acts only after being held (pointer, Enter or Space); letting go early resets it.
  function holdButton(iconName, label, holding, action) {
    let timer = null;
    const stop = () => { clearTimeout(timer); timer = null; button.classList.remove('holding'); };
    const start = () => {
      if (timer) return;
      button.classList.add('holding');
      timer = setTimeout(() => {
        stop();
        if (button.isConnected && button.closest('dialog')?.open) action();
      }, 850);
    };
    const isKey = e => e.key === 'Enter' || e.key === ' ';
    const button = h('button', { type: 'button', class: 'hold', title: 'Press and hold',
      onpointerdown: e => { if (e.button === 0) start(); }, onpointerup: stop, onpointerleave: stop, onpointercancel: stop, onblur: stop,
      onkeydown: e => { if (isKey(e)) { e.preventDefault(); if (!e.repeat) start(); } },
      onkeyup: e => { if (isKey(e)) { e.preventDefault(); stop(); } },
      oncontextmenu: e => e.preventDefault() },
    h('span', { class: 'holdFill', 'aria-hidden': 'true' }), icon(iconName),
    h('span', { class: 'holdText' }, h('span', {}, label), h('span', {}, holding)));
    return button;
  }

  function create(options = {}) {
    injectStyles();
    const kinds = { ...DEFAULT_KINDS, ...(options.kinds ?? {}) };
    const getContext = () => { try { return options.getContext?.() ?? {}; } catch { return {}; } };
    const storageKey = () => typeof options.storageKey === 'function' ? options.storageKey() : options.storageKey || 'promptbuilder.' + location.pathname;
    let items = null;
    let barCount = null, barEl = null, dialogEl = null, shown = null;
    const refreshers = new Set(); // trigger buttons' counters

    const all = () => {
      if (!items) {
        try { items = JSON.parse(localStorage.getItem(storageKey()) || '[]'); } catch { items = []; }
        if (!Array.isArray(items)) items = [];
      }
      return items;
    };
    const persist = () => { try { localStorage.setItem(storageKey(), JSON.stringify(all())); } catch { /* storage full or blocked */ } };
    // Saves quietly (e.g. after a note was dragged): no change notification.
    const save = persist;
    const changed = () => {
      persist();
      updateBar();
      for (const r of refreshers) r();
      options.onItemsChange?.(all());
    };

    const scopeOf = item => item.target?.scope ?? 'flow';
    const kindOf = item => kinds[item.kind] ?? { label: item.kind, plural: item.kind, topics: {} };
    const topicLabel = item => item.topic === 'other' ? item.custom : kindOf(item).topics[item.topic]?.[0] ?? item.topic;

    function targetText(target) {
      const where = target.where ? ` (${target.where})` : '';
      if (target.scope === 'section') {
        const sec = target.sectionTitle ? ` in the section “${target.sectionTitle}”` : '';
        return `“${target.label ?? ''}”${sec}${where}`;
      }
      if (target.on === 'flow') return `the whole flow “${target.flowTitle}”${where}`;
      return `the ${target.on === 'arrow' ? 'arrow' : 'box'} “${target.label}” in the flow “${target.flowTitle}”${where}`;
    }
    function sentence(item) {
      const kind = kindOf(item), t = targetText(item.target ?? {});
      return item.topic === 'other' ? `${kind.label} about ${t}, on: ${item.custom}.` : (kind.topics[item.topic]?.[1]?.(t) ?? `${kind.label} about ${t}.`);
    }
    function describe(item) {
      const t = item.target ?? {};
      const sub = t.scope === 'section' ? `${t.sectionTitle ? t.sectionTitle + ' › ' : ''}${t.label ?? ''}`
        : t.on === 'flow' ? `Whole flow: ${t.flowTitle}` : `${t.flowTitle} › ${t.label}`;
      return { title: `${kindOf(item).label} · ${topicLabel(item)}`, sub, note: `${kindOf(item).label}: ${topicLabel(item)}` + (item.text ? `\n${item.text}` : '') };
    }

    function buildText() {
      const list = all();
      const ctx = getContext();
      const source = ctx.source ? ` (${ctx.source})` : '';
      const hasFlow = list.some(i => scopeOf(i) === 'flow'), hasSection = list.some(i => scopeOf(i) === 'section');
      const what = hasFlow && hasSection ? 'the flowcharts and custom sections' : hasSection ? 'the custom sections' : 'the flowcharts';
      const header = ctx.header ?? `Feedback on ${what} of the code map "${ctx.title ?? (typeof document !== 'undefined' ? document.title : '')}"${source}.`;
      let n = 0;
      const parts = [];
      for (const [scope, title] of [['flow', null], ['section', 'Custom sections']]) {
        const blocks = Object.entries(kinds).map(([k, kind]) => [kind, list.filter(i => i.kind === k && scopeOf(i) === scope)]).filter(([, l]) => l.length)
          .map(([kind, l]) => `${kind.plural}:\n` + l.map(i => `${++n}. ${sentence(i)}`
            + (i.target?.meta ? `\n   Current state: ${i.target.meta}` : '')
            + (i.text ? `\n   ${i.text.replace(/\n/g, '\n   ')}` : '')).join('\n'));
        if (blocks.length) parts.push(...(title && hasFlow ? [`== ${title} ==`] : []), ...blocks);
      }
      const asks = list.some(i => i.kind !== 'question');
      return [header, ...parts, asks
        ? 'Answer the questions first. For each change, explain what it would change and wait for my OK before editing any code.'
        : 'Please answer these questions.'].join('\n\n');
    }

    // Shared form: kind + topic + details. `fixedKind` hides the kind select (triggers use one kind per scope).
    function form(target, { onAdded, compact } = {}) {
      const scope = target.scope ?? 'flow';
      const kindIds = Object.keys(kinds).filter(k => (kinds[k].scope ?? scope) === scope);
      const kind = h('select', { 'aria-label': 'Kind of feedback' }, kindIds.map(k => h('option', { value: k }, kinds[k].label)));
      const topic = h('select', { 'aria-label': 'Topic' });
      const custom = h('input', { type: 'text', placeholder: 'Your own topic', 'aria-label': 'Your own topic', hidden: '' });
      const text = h('textarea', { rows: '2', placeholder: 'Details (optional)', 'aria-label': 'Details' });
      const error = h('div', { class: 'formError', role: 'alert' });
      const fillTopics = preselect => {
        topic.replaceChildren(...Object.entries(kinds[kind.value].topics).map(([k, [label]]) => h('option', { value: k }, label)),
          h('option', { value: 'other' }, 'Other, I write the topic…'));
        if (preselect && kinds[kind.value].topics[preselect]) topic.value = preselect;
        custom.hidden = true;
      };
      kind.onchange = () => fillTopics();
      topic.onchange = () => { custom.hidden = topic.value !== 'other'; if (!custom.hidden) custom.focus(); };
      custom.oninput = () => { error.textContent = ''; };
      fillTopics(target.kind);
      if (compact && kindIds.length < 2) kind.hidden = true;
      const add = h('button', { type: 'button', onclick: () => {
        const own = custom.value.trim();
        if (topic.value === 'other' && !own) { error.textContent = 'Write your topic first.'; custom.focus(); return; }
        pushItem({ kind: kind.value, topic: topic.value, custom: own, text: text.value.trim(), target });
        text.value = custom.value = '';
        confirmButton(add, 'Added', 'Add to prompt', 1400);
        onAdded?.();
      } }, swapIcon('chat-centered-text', 'check'), h('span', {}, 'Add to prompt'));
      return { kind, topic, custom, text, error, add };
    }

    function pushItem(partial) {
      const item = { id: Date.now().toString(36) + Math.random().toString(36).slice(2, 5), ...partial };
      all().push(item);
      changed();
      return item;
    }

    function renderFeedbackBox(target) {
      const f = form(target);
      return h('div', { class: 'notes feedback' },
        h('h2', {}, icon('chat-centered-text'), 'Feedback for the prompt'),
        h('div', { class: 'rel' }, 'About ', h('strong', {}, target.on === 'flow' ? `the whole flow “${target.flowTitle}”` : target.label)),
        h('div', { class: 'fbRow' }, f.kind, f.topic), f.custom, f.text, f.error, h('div', { class: 'tourBar' }, f.add));
    }

    // A small "+ Not" button with a popover form; `target` may be an object or a function giving a fresh one on every open
    // (so `meta` can describe the values on screen at that moment).
    // `opts` is the button text or { compact, label }; compact gives a small "+" button for dense places.
    function createTriggerButton(target, opts = {}) {
      const o = typeof opts === 'string' ? { label: opts } : opts ?? {};
      const compact = !!o.compact;
      const buttonLabel = o.label ?? (compact ? '+' : '+ Not');
      const count = h('span', { hidden: '' });
      const button = h('button', { type: 'button', class: 'pb-trigger' + (compact ? ' pb-compact' : ''), 'aria-haspopup': 'dialog', 'aria-expanded': 'false', title: 'Bu bileşen hakkında prompt notu ekle' }, buttonLabel);
      const wrap = h('span', { class: 'pb-wrap' }, button);
      let pop = null, seen = false, sizeWatch = null;
      const current = () => ({ scope: 'section', ...(typeof target === 'function' ? target() : target) });
      const mine = () => { const t = current(); return all().filter(i => i.target?.scope === t.scope && i.target?.label === t.label && i.target?.where === t.where).length; };
      const refresh = () => {
        if (wrap.isConnected) seen = true;
        else if (seen) { refreshers.delete(refresh); return; } // its card was rebuilt
        const n = mine();
        button.classList.toggle('pb-has', n > 0);
        button.dataset.count = n || '';
      };
      refreshers.add(refresh);
      const close = () => {
        if (!pop) return;
        sizeWatch?.disconnect(); sizeWatch = null;
        pop.remove(); pop = null;
        button.setAttribute('aria-expanded', 'false');
        document.removeEventListener('pointerdown', outside, true);
        document.removeEventListener('keydown', onKey, true);
        window.removeEventListener('resize', place);
        document.removeEventListener('scroll', place, true);
      };
      // The popover is fixed to the viewport (so scrolling side panels never clip it) and clamped inside it.
      const place = () => {
        if (!pop) return;
        if (!wrap.isConnected) { close(); return; } // its card was rebuilt
        const b = button.getBoundingClientRect(), m = 8;
        const w = pop.offsetWidth, ph = pop.offsetHeight;
        let left = b.left + b.width / 2 < innerWidth / 2 ? b.left : b.right - w; // left half of the screen opens rightwards
        left = Math.max(m, Math.min(left, innerWidth - w - m));
        let top = b.bottom + 6;
        if (top + ph > innerHeight - m) top = b.top - ph - 6;
        top = Math.max(m, Math.min(top, innerHeight - ph - m));
        pop.style.left = left + 'px'; pop.style.top = top + 'px';
      };
      const outside = e => { if (!wrap.contains(e.target) && !pop?.contains(e.target)) close(); };
      const onKey = e => { if (e.key === 'Escape') { close(); button.focus(); } };
      const open = () => {
        const t = current();
        const f = form(t, { compact: true, onAdded: () => setTimeout(close, 700) });
        pop = h('div', { class: 'pb-pop feedback', role: 'dialog', 'aria-label': 'Prompt notu' },
          h('div', { class: 'pb-about' }, 'Hakkında: ', h('strong', {}, t.label ?? ''), t.meta ? h('span', { class: 'pb-meta' }, t.meta) : null),
          f.kind, f.topic, f.custom, f.text, f.error, h('div', { class: 'pb-actions' }, f.add,
            h('button', { type: 'button', onclick: close }, 'Kapat')));
        document.body.append(pop);
        place();
        if (typeof ResizeObserver !== 'undefined') { sizeWatch = new ResizeObserver(place); sizeWatch.observe(pop); }
        window.addEventListener('resize', place);
        document.addEventListener('scroll', place, true);
        button.setAttribute('aria-expanded', 'true');
        document.addEventListener('pointerdown', outside, true);
        document.addEventListener('keydown', onKey, true);
        f.topic.focus();
      };
      button.addEventListener('click', e => { e.stopPropagation(); pop ? close() : open(); });
      wrap.addEventListener('click', e => e.stopPropagation()); // cards may be clickable
      refresh();
      return wrap;
    }

    function updateBar() {
      if (!barEl) return;
      const n = all().length;
      if (shown && n > shown && barEl.animate && !matchMedia('(prefers-reduced-motion: reduce)').matches)
        barEl.animate([{ scale: 1 }, { scale: 1.08 }, { scale: 1 }], { duration: 350, easing: 'ease-out' });
      shown = n;
      barEl.hidden = !n;
      barCount.textContent = `Prompt · ${n} ${n === 1 ? 'item' : 'items'}`;
    }

    function showPrompt() {
      const dialog = dialogEl;
      const out = h('textarea', { readonly: '', rows: '14', 'aria-label': 'Prompt text' }, buildText());
      const copy = h('button', { type: 'button', onclick: async () => {
        try { await navigator.clipboard.writeText(out.value); } catch { out.select(); document.execCommand('copy'); }
        confirmButton(copy, 'Copied', 'Copy', 1600);
      } }, swapIcon('copy', 'check'), h('span', {}, 'Copy'));
      const clearAll = holdButton('trash', 'Clear all', 'Hold to clear…', () => { clear(); dialog.close(); });
      dialog.replaceChildren(
        h('h2', {}, icon('chat-centered-text'), 'Prompt'),
        ...all().map((item, index) => {
          const d = describe(item);
          return h('div', { class: 'noteRow' },
            h('div', { class: 'noteBody' }, d.title, h('small', {}, d.sub)),
            h('button', { type: 'button', class: 'mini', title: 'Remove from prompt', 'aria-label': 'Remove from prompt', onclick: () => {
              remove(index);
              if (all().length) showPrompt(); else dialog.close();
            } }, icon('trash')));
        }),
        out,
        h('div', { class: 'tourBar' }, copy, clearAll, h('button', { type: 'button', onclick: () => dialog.close() }, 'Close')));
      if (!dialog.open) dialog.showModal();
    }

    function mountBar(bar, dialog) {
      injectStyles();
      barEl = bar; dialogEl = dialog;
      bar.classList.add('pb-bar'); dialog.classList.add('pb-dialog');
      barCount = h('span');
      bar.replaceChildren(icon('chat-centered-text'), barCount,
        h('button', { type: 'button', onclick: () => showPrompt() }, icon('eye'), 'View prompt'));
      shown = null;
      updateBar();
    }

    const remove = index => { const [gone] = all().splice(index, 1); if (gone) changed(); };
    const clear = () => { items = []; changed(); };
    const add = item => pushItem(item);

    return { all, add, remove, clear, save, buildText, describe, renderFeedbackBox, createTriggerButton, mountBar, showPrompt, kinds };
  }

  global.PromptBuilder = { create, injectStyles, DEFAULT_KINDS };
})(typeof window !== 'undefined' ? window : globalThis);
