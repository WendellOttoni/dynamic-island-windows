// Roda em cada aba: acompanha o vídeo principal da página e avisa a extensão quando algo muda.
// Não lê nem envia nada além do estado do vídeo (título, posição, tocando ou não).
(() => {
  if (globalThis.__dynamicIsland) return; // já injetado nesta página
  globalThis.__dynamicIsland = true;

  // Só contam vídeos que já tocaram com som: ignora prévias mudas, anúncios e fundos animados.
  const qualified = new WeakSet();
  let main = null;
  let timer = 0;

  const area = v => {
    const r = v.getBoundingClientRect();
    return r.width * r.height;
  };
  const inPip = v => document.pictureInPictureElement === v;
  const audible = v => !v.paused && !v.muted && v.volume > 0;

  function pick() {
    const all = [...document.querySelectorAll('video')].filter(v => qualified.has(v));
    if (!all.length) return null;
    const pip = all.find(inPip);
    if (pip) return pip;
    const playing = all.filter(v => !v.paused && !v.ended);
    return (playing.length ? playing : all).reduce((a, b) => (area(b) > area(a) ? b : a));
  }

  function report() {
    timer = 0;
    main = pick();
    const state = main && {
      title: navigator.mediaSession?.metadata?.title || document.title,
      site: location.hostname,
      playing: !main.paused && !main.ended,
      position: main.currentTime,
      duration: Number.isFinite(main.duration) ? main.duration : 0,
      rate: main.playbackRate,
      pip: inPip(main),
      canPip: document.pictureInPictureEnabled && main.readyState > 0,
    };
    try {
      chrome.runtime.sendMessage({ type: 'state', state: state || null });
    } catch {
      // A extensão foi recarregada: este script ficou órfão.
    }
  }

  const schedule = () => {
    if (!timer) timer = setTimeout(report, 80);
  };

  function onEvent(event) {
    const v = event.target;
    if (!(v instanceof HTMLVideoElement)) return;
    if (!qualified.has(v)) {
      if (!audible(v) && !inPip(v)) return;
      qualified.add(v);
    }
    schedule();
    // O título da página costuma mudar um instante depois de o vídeo novo começar.
    if (event.type === 'playing' || event.type === 'loadedmetadata') setTimeout(report, 1500);
  }

  const events = ['play', 'playing', 'pause', 'ended', 'seeked', 'ratechange', 'durationchange',
    'loadedmetadata', 'volumechange', 'emptied', 'enterpictureinpicture', 'leavepictureinpicture'];
  for (const type of events) document.addEventListener(type, onEvent, true);

  addEventListener('pagehide', () => {
    try {
      chrome.runtime.sendMessage({ type: 'state', state: null });
    } catch { /* órfão */ }
  });

  chrome.runtime.onMessage.addListener(message => {
    switch (message?.cmd) {
      case 'report':
        report();
        break;
      case 'toggle':
        if (main) main.paused ? main.play().catch(() => {}) : main.pause();
        break;
      case 'seek':
        if (main && Number.isFinite(message.time)) main.currentTime = message.time;
        break;
      case 'exitPip':
        if (document.pictureInPictureElement) document.exitPictureInPicture().catch(() => {});
        break;
    }
  });

  // Vídeos que já estavam tocando quando o script entrou.
  for (const v of document.querySelectorAll('video')) if (audible(v) || inPip(v)) qualified.add(v);
  schedule();
})();
