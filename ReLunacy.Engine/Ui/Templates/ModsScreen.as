// Mods screen for A Crack in Time's main menu (MainMenu screen, mainmenu.swf).
// Injected by the LunaSDK loader into _root as its own clip; reuses mainmenu's symbols (ListClass) and functions.
// Chains _root.CreateOptions / _root.OptionSelected, so other mods injecting into MainMenu still work.
//
// Loader contract (ui version 1):
//   fscommand("Luna.GetMods", <path of this clip>)   -> the loader Invokes <path>.luna_addMod(guid, name, version,
//                                                       author, description, unsafe, iconUrl) per mod, then
//                                                       <path>.luna_endMods()
//   fscommand("Localize2", "luna.<guid>.<key>:<var>") -> the loader sets <var> from the mod's ui/lang/<code>.json
//   fscommand("Luna.<guid>.<command>", "a|b")        -> the owning mod's C++ callback

var self = this;
var path = String(this);
var guid = "%GUID%";
var mods = [];
var modsReady = false;
var isOpen = false;
var openedAt = 0;
var previousFocus;
var listDepth = 21000;

// Strings: English defaults, replaced by the loader's localized text when it answers Localize2.
var str_mods = "MODS";
var str_none = "NO MODS INSTALLED";
var str_by = "BY ";
fscommand("Localize2", "luna." + guid + ".mods:" + path + ".str_mods");
fscommand("Localize2", "luna." + guid + ".none:" + path + ".str_none");
fscommand("Localize2", "luna." + guid + ".by:" + path + ".str_by");

// iconUrl: a one-image movie (UiMovies.ImageMovie) the loader serves, or "" for the placeholder.
function luna_addMod(modGuid, name, version, author, description, unsafe, iconUrl) {
    mods.push([modGuid, name.toUpperCase() + "  " + version, author, description, iconUrl]);
}

function luna_endMods() {
    modsReady = true;
    if (isOpen) { buildList(); }
}

fscommand("Luna.GetMods", path);

// ---- Main menu entry ---------------------------------------------------------------------------------------

function addEntry() {
    var options = _root.mainOptions;
    if (options == undefined) { return; }
    for (var i = 0; i < options.length; i++) {
        if (options[i][0] == "luna_mods") { options[i][1] = str_mods; return; }
    }
    var at = options.length;
    for (var j = 0; j < options.length; j++) {
        if (options[j][0] == "options") { at = j; break; }
    }
    options.splice(at, 0, ["luna_mods", str_mods]);
}

var prevCreateOptions = _root.CreateOptions;
_root.CreateOptions = function() {
    addEntry();
    if (prevCreateOptions != undefined) { return prevCreateOptions.apply(_root, arguments); }
};

var prevOptionSelected = _root.OptionSelected;
_root.OptionSelected = function(index) {
    if (_root.mainOptions[index][0] == "luna_mods") {
        self.open();
        return;
    }
    if (prevOptionSelected != undefined) { return prevOptionSelected.apply(_root, arguments); }
};

// The menu may already be built when this clip arrives: add the entry for the next time it is.
addEntry();

// ---- Screen --------------------------------------------------------------------------------------------------

function listOptions(items, selectable) {
    return {
        looping: true, selector_bg: "undefined", listArray: items, defListDelta: 40, textBoxes: 1,
        showSelector: selectable, selectedTextFormat: "titleHighlightTextFormat", unselectedTextFormat: "titleGreyTextFormat",
        textAlignment: ["left"], textBoxArrayIndex: 1, textAutosize: [true], itemScale: 100, defTextWidth: 0
    };
}

function removeList() {
    _root.mainMenu.luna_modsTitle.removeMovieClip();
    _root.mainMenu.luna_modsList.removeMovieClip();
    _root.mainMenu.luna_modsInfo.removeMovieClip();
    _root.mainMenu.luna_modsIcons._visible = false;
}

var iconSize = 32;

// One icon a row, left of the list: a grey square, covered by the mod's icon movie when it loads.
// Rows are built once, then hidden and shown: the game opens at most 100 UI files per UI rebuild, an icon takes two.
function buildIcons(x, y) {
    if (_root.mainMenu.luna_modsIcons == undefined) {
        _root.mainMenu.createEmptyMovieClip("luna_modsIcons", listDepth + 3);
    }
    var icons = _root.mainMenu.luna_modsIcons;
    icons._visible = true;
    for (var i = 0; i < mods.length; i++) {
        if (icons["row" + i] != undefined) { continue; }
        var row = icons.createEmptyMovieClip("row" + i, i);
        row._x = x - iconSize - 12;
        row._y = y + i * 40 + (40 - iconSize) / 2;
        var back = row.createEmptyMovieClip("placeholder", 0);
        back.beginFill(0x404048, 100);
        back.moveTo(0, 0);
        back.lineTo(iconSize, 0);
        back.lineTo(iconSize, iconSize);
        back.lineTo(0, iconSize);
        back.lineTo(0, 0);
        back.endFill();
        var url = mods[i][4];
        if (url != undefined && url != "") {
            // Icon movies are 64x64 (UiMovies.ImageMovie). loadMovie replaces the clip it targets, so scale the parent.
            var holder = row.createEmptyMovieClip("icon", 1);
            holder._xscale = holder._yscale = iconSize / 64 * 100;
            holder.createEmptyMovieClip("content", 0).loadMovie(url);
        }
    }
}

function buildList() {
    removeList();
    var menu = _root.mainMenu;
    var x = _root.titleSafeXStart + 120;
    menu.attachMovie("ListClass", "luna_modsTitle", listDepth, listOptions([["title", str_mods]], false));
    menu.luna_modsTitle._x = x;
    menu.luna_modsTitle._y = 120;
    var items = mods.length > 0 ? mods : [["none", str_none]];
    menu.attachMovie("ListClass", "luna_modsList", listDepth + 1, listOptions(items, mods.length > 0));
    menu.luna_modsList._x = x;
    menu.luna_modsList._y = 190;
    menu.luna_modsList.SetSelection(1);
    if (mods.length > 0) { buildIcons(x, 190); }
    showInfo();
}

function showInfo() {
    _root.mainMenu.luna_modsInfo.removeMovieClip();
    if (mods.length == 0) { return; }
    var index = _root.mainMenu.luna_modsList._I;
    if (index == undefined) { index = 0; }
    var mod = mods[index];
    var lines = [["author", str_by + mod[2]], ["description", mod[3]]];
    _root.mainMenu.attachMovie("ListClass", "luna_modsInfo", listDepth + 2, listOptions(lines, false));
    _root.mainMenu.luna_modsInfo._x = _root.titleSafeXStart + 640;
    _root.mainMenu.luna_modsInfo._y = 190;
}

function setMenuVisible(visible) {
    _root.mainMenu.popupList._visible = visible;
    _root.mainMenu.popupList2._visible = visible;
}

function open() {
    if (isOpen) { return; }
    isOpen = true;
    openedAt = getTimer();
    previousFocus = _root.focus;
    _root.focus = "luna_mods";
    setMenuVisible(false);
    fscommand("playSound", "UI_OpeningMenu");
    buildList();
}

function close() {
    if (!isOpen) { return; }
    isOpen = false;
    removeList();
    setMenuVisible(true);
    _root.focus = previousFocus == undefined ? "mainMenu" : previousFocus;
    fscommand("playSound", "UI_ClosingMenu");
}

function pad() {
    return _root.PadValues != undefined ? _root.PadValues : _global.PadValues;
}

var keys = {};
keys.onKeyDown = function() {
    if (!self.isOpen || _root.focus != "luna_mods") { return; }
    // The press that opened the screen reaches this listener too.
    if (getTimer() - self.openedAt < 150) { return; }
    var p = self.pad();
    var list = _root.mainMenu.luna_modsList;
    if (p.IsDownPressed()) {
        fscommand("playSound", "UI_CursorMove");
        list.ChangeSelection(1);
        self.showInfo();
    } else if (p.IsUpPressed()) {
        fscommand("playSound", "UI_CursorMove");
        list.ChangeSelection(-1);
        self.showInfo();
    } else if (p.IsBackPressed()) {
        self.close();
    }
};
Key.addListener(keys);

this.onUnload = function() {
    Key.removeListener(keys);
    removeList();
    _root.mainMenu.luna_modsIcons.removeMovieClip();
};
