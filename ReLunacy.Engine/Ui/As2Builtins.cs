namespace ReLunacy.Engine.Ui;

/// <summary>ActionScript 2's own classes and functions, for suggestions: name(parameters):type|what it does.</summary>
internal static class As2Builtins
{
    internal sealed record Entry(string Name, string? Params, string? Type, string? Note);

    public static readonly Dictionary<string, List<Entry>> Members = new()
    {
        ["MovieClip"] = Read("""
            _x:Number|Left to right, in pixels, inside its parent
            _y:Number|Top to bottom, in pixels, inside its parent
            _xscale:Number|100 is its own size
            _yscale:Number|100 is its own size
            _width:Number|In pixels; setting it stretches what is inside
            _height:Number|In pixels; setting it stretches what is inside
            _alpha:Number|0 clear, 100 solid
            _visible:Boolean
            _rotation:Number|In degrees
            _name:String
            _parent:MovieClip|The clip it is in
            _currentframe:Number|Counted from 1
            _totalframes:Number
            _target:String|Its path, with slashes
            _url:String
            _xmouse:Number
            _ymouse:Number
            _lockroot:Boolean
            enabled:Boolean
            blendMode:String
            filters:Array
            cacheAsBitmap:Boolean
            scale9Grid:Object
            transform:Object
            focusEnabled:Boolean
            tabEnabled:Boolean
            useHandCursor:Boolean
            hitArea:MovieClip
            onEnterFrame()|Runs every frame while it is set
            onLoad()
            onUnload()|Runs when it is removed
            onKeyDown()
            onKeyUp()
            onPress()
            onRelease()
            onRollOver()
            onRollOut()
            onData()
            attachMovie(symbol, name, depth, settings):MovieClip|Makes a symbol inside this clip
            createEmptyMovieClip(name, depth):MovieClip|Makes an empty clip inside this one
            createTextField(name, depth, x, y, width, height):TextField|Makes a text field inside this clip
            duplicateMovieClip(name, depth, settings):MovieClip
            removeMovieClip()|Removes it; only for clips a script made
            loadMovie(url)|Shows a picture or movie in this clip: "img://name"
            unloadMovie()
            attachBitmap(bitmap, depth)
            getDepth():Number
            getNextHighestDepth():Number|A free depth in front of the others
            getInstanceAtDepth(depth):MovieClip
            swapDepths(other)|Another clip or a depth
            play()
            stop()
            gotoAndPlay(frame)|A number from 1, or a label
            gotoAndStop(frame)|A number from 1, or a label
            nextFrame()
            prevFrame()
            getBounds(space):Object|xMin, xMax, yMin, yMax
            getRect(space):Object
            hitTest(x, y, shape):Boolean
            localToGlobal(point)
            globalToLocal(point)
            setMask(mask)|Only shows where the mask clip is; null for no mask
            getURL(url, window)
            clear()|Erases what was drawn
            beginFill(colour, alpha)|0xRRGGBB, 0 to 100
            beginGradientFill(type, colours, alphas, ratios, matrix)
            endFill()
            lineStyle(thickness, colour, alpha)
            moveTo(x, y)
            lineTo(x, y)
            curveTo(controlX, controlY, x, y)
            """),
        ["TextField"] = Read("""
            text:String|Setting it loses the style: set it again with setTextFormat
            htmlText:String
            html:Boolean
            textWidth:Number|Width of the text itself, in pixels
            textHeight:Number
            length:Number
            autoSize:String|"left", "right", "center" or "none": the box grows with the text
            wordWrap:Boolean
            multiline:Boolean
            textColor:Number|0xRRGGBB
            border:Boolean
            borderColor:Number
            background:Boolean
            backgroundColor:Number
            embedFonts:Boolean
            selectable:Boolean
            type:String
            password:Boolean
            maxChars:Number
            restrict:String
            scroll:Number
            maxscroll:Number
            hscroll:Number
            maxhscroll:Number
            bottomScroll:Number
            numLines:Number
            antiAliasType:String
            gridFitType:String
            sharpness:Number
            thickness:Number
            variable:String
            filters:Array
            _x:Number
            _y:Number
            _width:Number|Resizes the box without stretching the text
            _height:Number|Resizes the box without stretching the text
            _xscale:Number|Stretches the text
            _yscale:Number|Stretches the text
            _alpha:Number|0 clear, 100 solid
            _visible:Boolean
            _rotation:Number
            _name:String
            _parent:MovieClip
            setTextFormat(format)|Or (from, to, format), for some of the letters
            getTextFormat(from, to):TextFormat
            setNewTextFormat(format)|For text set after this
            getNewTextFormat():TextFormat
            replaceText(from, to, text)
            replaceSel(text)
            removeTextField()
            getDepth():Number
            addListener(listener)
            removeListener(listener)
            setImageSubstitutions(images)|Pictures in place of letters
            onChanged()
            """),
        ["TextFormat"] = Read("""
            font:String
            size:Number
            color:Number|0xRRGGBB
            bold:Boolean
            italic:Boolean
            underline:Boolean
            align:String|"left", "right", "center" or "justify"
            leading:Number|Space between lines
            letterSpacing:Number
            kerning:Boolean
            leftMargin:Number
            rightMargin:Number
            indent:Number
            blockIndent:Number
            bullet:Boolean
            url:String
            target:String
            tabStops:Array
            getTextExtent(text, width):Object
            """),
        ["String"] = Read("""
            length:Number
            charAt(index):String
            charCodeAt(index):Number
            concat(text):String
            indexOf(text, start):Number|-1 when it isn't there
            lastIndexOf(text, start):Number
            slice(from, to):String
            split(separator):Array
            substr(from, length):String
            substring(from, to):String
            toLowerCase():String
            toUpperCase():String
            """),
        ["Array"] = Read("""
            length:Number
            push(value):Number|Adds at the end
            pop():Object|Takes the last one out
            shift():Object|Takes the first one out
            unshift(value):Number|Adds at the start
            splice(from, count, value):Array|Takes some out and puts others in their place
            slice(from, to):Array
            concat(values):Array
            join(separator):String
            reverse():Array
            sort(compare):Array
            sortOn(field, options):Array
            """),
        ["Number"] = Read("toFixed(digits):String\ntoPrecision(digits):String"),
        ["Function"] = Read("apply(self, arguments)|Calls it on an object, with a list of values\ncall(self, value)|Calls it on an object\nprototype:Object\nlength:Number"),
        ["Object"] = Read("""
            hasOwnProperty(name):Boolean
            toString():String
            valueOf():Object
            addProperty(name, getter, setter):Boolean
            watch(name, callback):Boolean
            unwatch(name):Boolean
            isPrototypeOf(object):Boolean
            isPropertyEnumerable(name):Boolean
            registerClass(symbol, class)|Object.registerClass: instances of the symbol are made with the class
            constructor:Function
            __proto__:Object
            __resolve:Function
            """),
        ["Color"] = Read("setRGB(colour)|0xRRGGBB\ngetRGB():Number\nsetTransform(transform)|ra rb ga gb ba bb aa ab\ngetTransform():Object"),
        ["Date"] = Read("""
            getTime():Number
            getFullYear():Number
            getMonth():Number|0 to 11
            getDate():Number
            getDay():Number
            getHours():Number
            getMinutes():Number
            getSeconds():Number
            getMilliseconds():Number
            """),
        ["Sound"] = Read("attachSound(name)\nstart(offset, loops)\nstop()\nsetVolume(volume)\nloadSound(url, streaming)\nonLoad()\nonSoundComplete()"),
        ["LoadVars"] = Read("load(url)\nsend(url)\nsendAndLoad(url, target)\nonLoad(success)\nonData(text)\ndecode(text)"),
        ["XML"] = Read("load(url)\nparseXML(text)\nfirstChild:Object\nchildNodes:Array\nattributes:Object\nnodeName:String\nnodeValue:String\nnextSibling:Object\nignoreWhite:Boolean\nonLoad(success)\ncreateElement(name)\nappendChild(node)\nloaded:Boolean\nstatus:Number"),
        ["MovieClipLoader"] = Read("loadClip(url, target)\nunloadClip(target)\naddListener(listener)\nremoveListener(listener)\ngetProgress(target):Object"),
    };

    /// <summary>What is on the class itself: Math.floor.</summary>
    public static readonly Dictionary<string, List<Entry>> Statics = new()
    {
        ["Math"] = Read("""
            PI:Number
            E:Number
            LN2:Number
            LN10:Number
            SQRT2:Number
            SQRT1_2:Number
            abs(x):Number
            ceil(x):Number|Rounds up
            floor(x):Number|Rounds down
            round(x):Number
            max(a, b):Number
            min(a, b):Number
            random():Number|From 0 up to 1
            pow(x, power):Number
            sqrt(x):Number
            sin(x):Number
            cos(x):Number
            tan(x):Number
            asin(x):Number
            acos(x):Number
            atan(x):Number
            atan2(y, x):Number
            exp(x):Number
            log(x):Number
            """),
        ["Key"] = Read("""
            addListener(listener)|Its onKeyDown runs on each press
            removeListener(listener)
            getCode():Number|The key last pressed
            getAscii():Number
            isDown(code):Boolean
            isToggled(code):Boolean
            UP:Number
            DOWN:Number
            LEFT:Number
            RIGHT:Number
            ENTER:Number
            ESCAPE:Number
            SPACE:Number
            BACKSPACE:Number
            TAB:Number
            SHIFT:Number
            CONTROL:Number
            HOME:Number
            END:Number
            PGUP:Number
            PGDN:Number
            INSERT:Number
            DELETEKEY:Number
            CAPSLOCK:Number
            """),
        ["Mouse"] = Read("addListener(listener)\nremoveListener(listener)\nshow()\nhide()"),
        ["Stage"] = Read("width:Number\nheight:Number\nscaleMode:String\nalign:String\naddListener(listener)\nremoveListener(listener)\nshowMenu:Boolean\nvisibleRect:Object\nsafeRect:Object\noriginalRect:Object"),
        ["String"] = Read("fromCharCode(code):String"),
        ["Object"] = Read("registerClass(symbol, class)|Instances of the symbol are made with the class"),
        ["Number"] = Read("MAX_VALUE:Number\nMIN_VALUE:Number\nNaN:Number\nNEGATIVE_INFINITY:Number\nPOSITIVE_INFINITY:Number"),
        ["Array"] = Read("CASEINSENSITIVE:Number\nDESCENDING:Number\nNUMERIC:Number\nUNIQUESORT:Number\nRETURNINDEXEDARRAY:Number"),
        ["Selection"] = Read("setFocus(target)\ngetFocus():String\naddListener(listener)\nremoveListener(listener)\nsetSelection(from, to)\ngetBeginIndex():Number\ngetEndIndex():Number\ngetCaretIndex():Number"),
        ["AsBroadcaster"] = Read("initialize(object)"),
        ["System"] = Read("capabilities:Object\nsecurity:Object"),
        ["_global"] = Read("gfxExtensions:Boolean|Scaleform's additions\ngfxPlayer:Boolean\ngfxLanguage:String"),
    };

    public static readonly List<Entry> Functions = Read("""
        fscommand(command, value)|Asks the game or LunaSDK to do something
        trace(message)|Writes to the console
        getTimer():Number|Milliseconds since the movie started
        setInterval(function, milliseconds, value):Number|Or (object, "function", milliseconds)
        clearInterval(id)
        parseInt(text, base):Number
        parseFloat(text):Number
        isNaN(value):Boolean
        isFinite(value):Boolean
        String(value):String
        Number(value):Number
        Boolean(value):Boolean
        escape(text):String
        unescape(text):String
        eval(path):Object
        getVersion():String
        updateAfterEvent()
        ASSetPropFlags(object, names, set, clear)
        getURL(url, window)
        loadMovie(url, target)
        loadMovieNum(url, level)
        unloadMovie(target)
        loadVariables(url, target)
        removeMovieClip(target)
        duplicateMovieClip(target, name, depth)
        targetPath(clip):String
        getProperty(target, name):Object
        setProperty(target, name, value)
        random(below):Number
        int(value):Number
        chr(code):String
        ord(text):Number
        length(text):Number
        substring(text, from, count):String
        nextFrame()
        prevFrame()
        nextScene()
        prevScene()
        play()
        stop()
        stopAllSounds()
        gotoAndPlay(frame)
        gotoAndStop(frame)
        call(frame)
        """);

    public static readonly string[] Keywords =
    [
        "break", "case", "class", "continue", "default", "delete", "do", "else", "extends", "false", "for", "function", "if", "in", "instanceof",
        "new", "null", "return", "static", "super", "switch", "this", "true", "typeof", "undefined", "var", "void", "while", "with",
    ];

    /// <summary>Names of the language that aren't in the lists above.</summary>
    public static readonly HashSet<string> Others =
    [
        "_root", "_global", "_level0", "_parent", "arguments", "Infinity", "NaN", "flash", "mx", "public", "private", "dynamic", "implements", "interface", "import", "get", "set",
        "newline", "eq", "ne", "lt", "gt", "le", "ge", "and", "or", "not", "add", "maxscroll", "scroll", "_quality", "_soundbuftime", "_focusrect", "_highquality", "Error", "Accessibility",
        "BitmapData", "Point", "Rectangle", "Matrix", "ColorTransform", "DropShadowFilter", "GlowFilter", "BlurFilter", "ColorMatrixFilter", "ContextMenu", "NetStream", "NetConnection",
        "Video", "Microphone", "Camera", "SharedObject", "LocalConnection", "XMLNode", "XMLSocket", "Button", "TextSnapshot", "PrintJob", "StyleSheet", "Boolean",
    ];

    /// <summary>What LunaSDK answers, beside what the game's own movies ask for.</summary>
    public static readonly Dictionary<string, string> Commands = new()
    {
        ["Luna.GetMods"] = "LunaSDK: lists the installed mods. Value: String(this). Calls luna_addMod for each, then luna_endMods",
        ["Luna.GetConfig"] = "LunaSDK: lists a mod's settings. Value: String(this) + \"|\" + guid. Calls luna_addConfig for each, then luna_endConfig",
        ["Luna.StepConfig"] = "LunaSDK: changes a setting. Value: String(this) + \"|\" + guid + \"|\" + key + \"|\" + steps. Calls luna_setConfig",
        ["Luna.SaveConfig"] = "LunaSDK: writes a mod's settings to its file. Value: the mod's guid",
        ["Localize2"] = "Puts a text in a variable. Value: \"TAG:path.variable\"",
        ["playSound"] = "Plays a sound by name",
    };

    public static List<Entry> Read(string lines)
    {
        var list = new List<Entry>();
        foreach (string raw in lines.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int bar = raw.IndexOf('|');
            string head = bar < 0 ? raw : raw[..bar];
            int open = head.IndexOf('('), close = head.LastIndexOf(')');
            int colon = head.IndexOf(':', open < 0 ? 0 : close);
            string name = open >= 0 ? head[..open] : colon >= 0 ? head[..colon] : head;
            list.Add(new Entry(name, open >= 0 ? head[(open + 1)..close] : null, colon >= 0 ? head[(colon + 1)..] : null, bar < 0 ? null : raw[(bar + 1)..]));
        }
        return list;
    }
}
