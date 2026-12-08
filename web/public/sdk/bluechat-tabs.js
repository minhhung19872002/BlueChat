/*
 * BlueChat tab SDK (docs/00 D87). Load it in a page shown as a BlueChat app tab:
 *   <script src="https://<your BlueChat>/sdk/bluechat-tabs.js"></script>
 *   const context = await BlueChatTabs.getContext();   // { user, tenant, team, channel, locale, theme }
 *   const { token, expiresAt } = await BlueChatTabs.getAuthToken();   // aud = api://<your client id>, scp = access_as_user
 *   BlueChatTabs.onThemeChange(function (theme) { ... });   // "light" | "dark" | "contrast", whenever the person changes it
 * Send the token to your own server and check it there (BlueID's JWKS); do not keep it in the page. Errors reject with an
 * Error whose `code` is BlueChat's (app_sso_not_configured, app_sso_denied, app_blocked, not_in_tab, timeout).
 */
(function () {
  "use strict";
  var next = 0;
  var pending = {};
  var themeHandlers = [];
  window.addEventListener("message", function (event) {
    if (event.source !== window.parent) return;
    var data = event.data;
    if (data && data.bluechat === 1 && data.event === "themeChange") {
      themeHandlers.slice().forEach(function (handler) { handler(data.theme); });
      return;
    }
    if (!data || data.bluechat !== 1 || !pending[data.id]) return;
    var call = pending[data.id];
    delete pending[data.id];
    if (data.error) {
      var error = new Error(data.error.message || data.error.code);
      error.code = data.error.code;
      call.reject(error);
    } else {
      call.resolve(data.result);
    }
  });

  function ask(method) {
    return new Promise(function (resolve, reject) {
      if (window.parent === window) {
        var outside = new Error("not shown in a BlueChat tab");
        outside.code = "not_in_tab";
        reject(outside);
        return;
      }

      var id = ++next;
      pending[id] = { resolve: resolve, reject: reject };
      // The request carries no secret; BlueChat answers only to this frame, at its origin, if the app allows that origin.
      window.parent.postMessage({ bluechat: 1, id: id, method: method }, "*");
      setTimeout(function () {
        if (!pending[id]) return;
        delete pending[id];
        var late = new Error("BlueChat did not answer");
        late.code = "timeout";
        reject(late);
      }, 15000);
    });
  }

  window.BlueChatTabs = {
    getContext: function () { return ask("getContext"); },
    getAuthToken: function () { return ask("getAuthToken"); },
    /** Calls handler(theme) on every change from now on; resolves with the theme now. */
    onThemeChange: function (handler) {
      themeHandlers.push(handler);
      return ask("onThemeChange").then(function (result) { return result.theme; });
    },
  };
})();
