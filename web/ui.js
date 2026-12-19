'use strict';

// GeoPulse UI-слой без сборки и зависимостей. Подключается на всех страницах
// после common.js. Единственная задача — открыть AI-ассистента, если страница
// открыта со ссылкой /?open=ai: для этого отправляется событие
// geopulse:open-chat, которое обрабатывает app.js.
(function () {
  const PATH = (window.location && window.location.pathname) || '/';
  const IS_MAP_PAGE = PATH === '/' || /\/index\.html$/.test(PATH);

  function openChatFromQuery() {
    if (!IS_MAP_PAGE) {
      return;
    }
    let requested = false;
    try {
      requested = new URLSearchParams(window.location.search).get('open') === 'ai';
    } catch (error) {
      requested = false;
    }
    if (requested) {
      // Даём app.js завершить синхронную регистрацию обработчиков.
      window.setTimeout(() => {
        document.dispatchEvent(new CustomEvent('geopulse:open-chat'));
      }, 700);
    }
  }

  function init() {
    openChatFromQuery();
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', init);
  } else {
    init();
  }
})();
