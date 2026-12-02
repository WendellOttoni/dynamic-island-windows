// Ponte com o app Dynamic Island: conversa só com o próprio computador (127.0.0.1).
// Se o app não estiver aberto, a extensão fica parada e tenta de novo de tempos em tempos.
const APP_URL = 'ws://127.0.0.1:38917/';

let socket = null;
const videos = new Map(); // tabId → estado do vídeo principal da aba
let pushTimer = 0;

function connect() {
  if (socket) return;
  let ws;
  try {
    ws = new WebSocket(APP_URL);
  } catch {
    return;
  }
  socket = ws;
  ws.onopen = () => {
    push();
    askAllTabs();
  };
  ws.onmessage = event => {
    let message;
    try {
      message = JSON.parse(event.data);
    } catch {
      return;
    }
    handle(message);
  };
  ws.onclose = ws.onerror = () => {
    if (socket === ws) socket = null;
  };
}

function send(message) {
  if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify(message));
}

function push() {
  pushTimer = 0;
  send({ type: 'videos', list: [...videos].map(([tabId, state]) => ({ tabId, ...state })) });
}

const schedulePush = () => {
  if (!pushTimer) pushTimer = setTimeout(push, 100);
};

async function askAllTabs() {
  for (const tab of await chrome.tabs.query({})) {
    chrome.tabs.sendMessage(tab.id, { cmd: 'report' }).catch(() => {});
  }
}

// Abas abertas antes de a extensão ser instalada ainda não têm o script de acompanhamento.
async function injectAllTabs() {
  for (const tab of await chrome.tabs.query({ url: ['http://*/*', 'https://*/*'] })) {
    chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ['content.js'] }).catch(() => {});
  }
}

// O navegador só aceita abrir picture-in-picture com um gesto do usuário, e um pedido vindo do app
// não conta. A API de depuração permite marcar a chamada como gesto; ela fica ligada só durante o pedido.
const PIP_EXPRESSION = `(() => {
  const all = [...document.querySelectorAll('video')].filter(v => v.readyState > 0);
  if (!all.length) return 'nenhum vídeo nesta aba';
  const area = v => { const r = v.getBoundingClientRect(); return r.width * r.height; };
  const playing = all.filter(v => !v.paused && !v.ended);
  const video = (playing.length ? playing : all).reduce((a, b) => (area(b) > area(a) ? b : a));
  video.removeAttribute('disablepictureinpicture');
  return video.requestPictureInPicture().then(() => 'ok', e => e.message);
})()`;

async function enterPip(tabId) {
  const target = { tabId };
  let result;
  try {
    await chrome.debugger.attach(target, '1.3');
    try {
      const reply = await chrome.debugger.sendCommand(target, 'Runtime.evaluate', {
        expression: PIP_EXPRESSION,
        userGesture: true,
        awaitPromise: true,
        returnByValue: true,
      });
      result = reply?.result?.value ?? 'sem resposta';
    } finally {
      await chrome.debugger.detach(target).catch(() => {});
    }
  } catch (error) {
    result = error.message;
  }
  send({ type: 'pipResult', tabId, ok: result === 'ok', error: result === 'ok' ? '' : String(result) });
}

function handle(message) {
  switch (message.cmd) {
    case 'pip':
      enterPip(message.tabId);
      break;
    case 'exitPip':
    case 'toggle':
    case 'seek':
      chrome.tabs.sendMessage(message.tabId, message).catch(() => {});
      break;
    // 'ping' só mantém a extensão acordada.
  }
}

chrome.runtime.onMessage.addListener((message, sender) => {
  if (message?.type !== 'state' || !sender.tab || sender.frameId !== 0) return;
  connect();
  if (message.state) videos.set(sender.tab.id, message.state);
  else videos.delete(sender.tab.id);
  schedulePush();
});

chrome.tabs.onRemoved.addListener(tabId => {
  if (videos.delete(tabId)) schedulePush();
});

chrome.tabs.onUpdated.addListener((tabId, change) => {
  // Navegou para outra página: o estado antigo não vale mais (a página nova informa o dela).
  if (change.status === 'loading' && change.url && videos.delete(tabId)) schedulePush();
});

chrome.alarms.onAlarm.addListener(connect);

chrome.runtime.onInstalled.addListener(() => {
  chrome.alarms.create('reconectar', { periodInMinutes: 0.5 });
  injectAllTabs();
});

chrome.runtime.onStartup.addListener(() => {
  chrome.alarms.create('reconectar', { periodInMinutes: 0.5 });
});

connect();
