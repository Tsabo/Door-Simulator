// Per-browser view preferences (reader scale, LCD style, ...). Stored in localStorage next to the
// theme mode; values are plain strings and the C# side owns parsing and defaults.
window.doorsimPrefs = {
    prefix: "doorsim.",

    get: function (key) {
        try {
            return localStorage.getItem(this.prefix + key);
        } catch (e) {
            return null;
        }
    },

    set: function (key, value) {
        try {
            localStorage.setItem(this.prefix + key, value);
        } catch (e) {
            // Storage blocked: the choice just won't survive a reload.
        }
    }
};
