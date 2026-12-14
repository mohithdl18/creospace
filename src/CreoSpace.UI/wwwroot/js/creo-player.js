// Minimal platform interop (no application logic): video time for review comments, a global key listener, and clipboard copy.
// (Framework-permitted platform interop; no application logic lives here.)
window.creoPlayer = {
  currentTime: function (id) {
    var v = document.getElementById(id);
    return v && !isNaN(v.currentTime) ? v.currentTime : null;
  },
  seek: function (id, seconds) {
    var v = document.getElementById(id);
    if (!v) return;
    v.currentTime = seconds;
    v.pause();
  }
};

// Keyboard shortcuts: forwards a few global key presses to .NET (Ctrl/Cmd+K, "/", "n", "?", Escape).
// The handling itself lives in MainLayout; this only listens, because Blazor has no document-level key event.
window.creoKeys = {
  _handler: null,
  register: function (dotnet) {
    if (window.creoKeys._handler) document.removeEventListener('keydown', window.creoKeys._handler);
    window.creoKeys._handler = function (e) {
      var t = e.target, typing = t && (t.tagName === 'INPUT' || t.tagName === 'TEXTAREA' || t.tagName === 'SELECT' || t.isContentEditable);
      if ((e.ctrlKey || e.metaKey) && (e.key === 'k' || e.key === 'K')) {
        e.preventDefault();
        var s = document.getElementById('cs-global-search');
        if (s) { s.focus(); s.select(); }
        return;
      }
      if (typing || e.ctrlKey || e.metaKey || e.altKey) return;
      if (e.key === '/') { e.preventDefault(); var g = document.getElementById('cs-global-search'); if (g) g.focus(); return; }
      if (e.key === 'n' || e.key === 'N' || e.key === '?') { e.preventDefault(); dotnet.invokeMethodAsync('OnShortcut', e.key.toLowerCase()); }
    };
    document.addEventListener('keydown', window.creoKeys._handler);
  },
  unregister: function () {
    if (window.creoKeys._handler) document.removeEventListener('keydown', window.creoKeys._handler);
    window.creoKeys._handler = null;
  }
};

// Clipboard: copies text; falls back to a hidden textarea where the async clipboard API is unavailable.
window.creoClipboard = {
  copy: async function (text) {
    try { if (navigator.clipboard && window.isSecureContext) { await navigator.clipboard.writeText(text); return true; } } catch (e) { }
    try {
      var t = document.createElement('textarea');
      t.value = text; t.setAttribute('readonly', ''); t.style.position = 'fixed'; t.style.opacity = '0';
      document.body.appendChild(t); t.select();
      var ok = document.execCommand('copy');
      document.body.removeChild(t);
      return ok;
    } catch (e) { return false; }
  }
};
