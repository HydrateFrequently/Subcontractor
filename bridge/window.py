"""The Subcontractor window and its tray icon. Needs only Python: Tkinter for the window, and for the tray the desktop's own interface.

Tkinter runs in the main thread. The bridge and the tray run in other threads and only set fields or add to a queue, which tick() reads.
"""
import os, queue, struct, sys, threading, time, zlib
import tkinter as tk
from tkinter import messagebox

NAVY, CYAN, AMBER = (22, 50, 74), (89, 204, 255), (255, 194, 75)
BACK, PANEL, TEXT, DIM, BLUE, GOLD = "#16324a", "#21455f", "#ffffff", "#b4cbdb", "#59ccff", "#ffc24b"


def picture(size):
    """subcontractor.svg as RGBA bytes."""
    def at(x, y):
        dx, dy = max(14 - x, x - 50, 0), max(14 - y, y - 50, 0)
        if dx * dx + dy * dy > 196:
            return None
        if y <= 15 and (x - 33) ** 2 + (y - 15) ** 2 <= 49:
            return AMBER
        if any(a <= x < a + 2 and b <= y < b + 3 for a, b in ((15, 34), (19, 34), (15, 41), (19, 41), (30, 23), (35, 23), (30, 30), (35, 30), (30, 37), (35, 37))):
            return NAVY
        if any(a <= x < c and b <= y < d for a, b, c, d in ((8, 50, 56, 54), (12, 30, 24, 50), (27, 18, 39, 50), (42, 36, 52, 50))):
            return CYAN
        return NAVY
    out, step = bytearray(), 64 / size
    for j in range(size):
        for i in range(size):
            s = [c for c in (at((i + a) * step, (j + b) * step) for a in (.25, .75) for b in (.25, .75)) if c]
            out += bytes(sum(c[k] for c in s) // len(s) for k in range(3)) + bytes([255 * len(s) // 4]) if s else bytes(4)
    return bytes(out)


def png(size):
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    raw = picture(size)
    rows = b"".join(b"\0" + raw[i:i + size * 4] for i in range(0, len(raw), size * 4))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")


class Tray:
    """here: the icon is visible. settled: we know whether it is. opened and leave are called from the tray's own thread."""

    def __init__(self, opened, leave):
        self.opened, self.leave = opened, leave
        self.here, self.settled = False, False
        threading.Thread(target=self.guard, daemon=True).start()

    def guard(self):
        try:
            self.work()
        except Exception as e:  # no tray on this system: the window then has its own Exit button
            print(f"No tray icon: {type(e).__name__}: {e}", flush=True)
        self.here, self.settled = False, True

    def work(self):
        raise NotImplementedError("not supported on this system")

    def close(self):
        pass


class LinuxTray(Tray):
    """StatusNotifierItem and its menu over D-Bus: KDE, and most other desktops. GNOME needs an extension for it."""
    XML = """<node>
<interface name="org.kde.StatusNotifierItem">
 <property name="Category" type="s" access="read"/><property name="Id" type="s" access="read"/><property name="Title" type="s" access="read"/>
 <property name="Status" type="s" access="read"/><property name="WindowId" type="i" access="read"/><property name="IconName" type="s" access="read"/>
 <property name="IconPixmap" type="a(iiay)" access="read"/><property name="ToolTip" type="(sa(iiay)ss)" access="read"/>
 <property name="ItemIsMenu" type="b" access="read"/><property name="Menu" type="o" access="read"/>
 <method name="Activate"><arg type="i" direction="in"/><arg type="i" direction="in"/></method>
 <method name="SecondaryActivate"><arg type="i" direction="in"/><arg type="i" direction="in"/></method>
 <method name="ContextMenu"><arg type="i" direction="in"/><arg type="i" direction="in"/></method>
 <method name="Scroll"><arg type="i" direction="in"/><arg type="s" direction="in"/></method>
 <method name="ProvideXdgActivationToken"><arg type="s" direction="in"/></method>
</interface>
<interface name="com.canonical.dbusmenu">
 <property name="Version" type="u" access="read"/><property name="TextDirection" type="s" access="read"/>
 <property name="Status" type="s" access="read"/><property name="IconThemePath" type="as" access="read"/>
 <method name="GetLayout"><arg type="i" direction="in"/><arg type="i" direction="in"/><arg type="as" direction="in"/><arg type="u" direction="out"/><arg type="(ia{sv}av)" direction="out"/></method>
 <method name="GetGroupProperties"><arg type="ai" direction="in"/><arg type="as" direction="in"/><arg type="a(ia{sv})" direction="out"/></method>
 <method name="GetProperty"><arg type="i" direction="in"/><arg type="s" direction="in"/><arg type="v" direction="out"/></method>
 <method name="Event"><arg type="i" direction="in"/><arg type="s" direction="in"/><arg type="v" direction="in"/><arg type="u" direction="in"/></method>
 <method name="EventGroup"><arg type="a(isvu)" direction="in"/><arg type="ai" direction="out"/></method>
 <method name="AboutToShow"><arg type="i" direction="in"/><arg type="b" direction="out"/></method>
 <method name="AboutToShowGroup"><arg type="ai" direction="in"/><arg type="ai" direction="out"/><arg type="ai" direction="out"/></method>
</interface></node>"""
    WATCHER = "org.kde.StatusNotifierWatcher"

    def work(self):
        from gi.repository import Gio, GLib
        V = GLib.Variant
        context = GLib.MainContext.new()
        context.push_thread_default()
        self.loop = GLib.MainLoop.new(context, False)
        bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
        argb = []
        for size in (22, 32, 64):
            p = picture(size)
            argb.append((size, size, b"".join(p[i + 3:i + 4] + p[i:i + 3] for i in range(0, len(p), 4))))
        item = {"Category": V("s", "ApplicationStatus"), "Id": V("s", "subcontractor"), "Title": V("s", "Subcontractor"), "Status": V("s", "Active"),
                "WindowId": V("i", 0), "IconName": V("s", ""), "IconPixmap": V("a(iiay)", argb), "ToolTip": V("(sa(iiay)ss)", ("", [], "Subcontractor", "")),
                "ItemIsMenu": V("b", False), "Menu": V("o", "/Menu")}
        menu = {"Version": V("u", 3), "TextDirection": V("s", "ltr"), "Status": V("s", "normal"), "IconThemePath": V("as", [])}
        entries = {0: {"children-display": V("s", "submenu")}, 1: {"label": V("s", "Open")}, 2: {"label": V("s", "Exit")}}
        actions = {1: self.opened, 2: self.leave}

        def layout(i):
            return i, entries[i], [V("(ia{sv}av)", layout(k)) for k in (1, 2)] if i == 0 else []

        def clicked(i, kind):
            if kind == "clicked" and i in actions:
                actions[i]()

        def call(bus, sender, path, interface, method, args, reply):
            a, r = args.unpack(), None
            if method in ("Activate", "SecondaryActivate"):
                self.opened()
            elif method == "GetLayout":
                if a[0] not in entries:
                    return reply.return_dbus_error("org.freedesktop.DBus.Error.InvalidArgs", "no such entry")
                r = V("(u(ia{sv}av))", (1, layout(a[0])))
            elif method == "GetGroupProperties":
                r = V("(a(ia{sv}))", ([(i, entries[i]) for i in a[0] or entries if i in entries],))
            elif method == "GetProperty":
                value = entries.get(a[0], {}).get(a[1])
                if value is None:
                    return reply.return_dbus_error("org.freedesktop.DBus.Error.InvalidArgs", "no such property")
                r = V("(v)", (value,))
            elif method == "Event":
                clicked(a[0], a[1])
            elif method == "EventGroup":
                for e in a[0]:
                    clicked(e[0], e[1])
                r = V("(ai)", ([],))
            elif method == "AboutToShow":
                r = V("(b)", (False,))
            elif method == "AboutToShowGroup":
                r = V("(aiai)", ([], []))
            reply.return_value(r)

        node = Gio.DBusNodeInfo.new_for_xml(self.XML)
        for path, interface, values in (("/StatusNotifierItem", node.interfaces[0], item), ("/Menu", node.interfaces[1], menu)):
            bus.register_object(path, interface, call, lambda bus, sender, path, interface, name, values=values: values[name], None)

        def appeared(*_):
            try:
                bus.call_sync(self.WATCHER, "/StatusNotifierWatcher", self.WATCHER, "RegisterStatusNotifierItem", V("(s)", (bus.get_unique_name(),)), None, 0, 3000, None)
                host = bus.call_sync(self.WATCHER, "/StatusNotifierWatcher", "org.freedesktop.DBus.Properties", "Get", V("(ss)", (self.WATCHER, "IsStatusNotifierHostRegistered")), None, 0, 3000, None)
                self.here = bool(host.unpack()[0])
            except GLib.Error as e:
                print("No tray icon:", e.message, flush=True)
                self.here = False
            self.settled = True

        def vanished(*_):
            self.here, self.settled = False, True
        # Also registers again when the desktop's panel restarts.
        Gio.bus_watch_name_on_connection(bus, self.WATCHER, Gio.BusNameWatcherFlags.NONE, appeared, vanished)
        self.loop.run()

    def close(self):
        if getattr(self, "loop", None):
            self.loop.quit()


class WindowsTray(Tray):
    """Shell_NotifyIcon with a hidden window. Tested in Wine only, see tests/test_windows.py."""

    def work(self):
        import ctypes as c
        from ctypes import wintypes as w
        user, shell, kernel = c.WinDLL("user32", use_last_error=True), c.WinDLL("shell32", use_last_error=True), c.WinDLL("kernel32", use_last_error=True)
        LRESULT = c.c_ssize_t
        PROC = c.WINFUNCTYPE(LRESULT, w.HWND, w.UINT, w.WPARAM, w.LPARAM)

        class Class(c.Structure):
            _fields_ = [("style", w.UINT), ("proc", PROC), ("a", c.c_int), ("b", c.c_int), ("instance", w.HINSTANCE), ("icon", w.HICON),
                        ("cursor", w.HANDLE), ("brush", w.HANDLE), ("menu", w.LPCWSTR), ("name", w.LPCWSTR)]

        class Data(c.Structure):
            _fields_ = [("size", w.DWORD), ("hwnd", w.HWND), ("id", w.UINT), ("flags", w.UINT), ("message", w.UINT), ("icon", w.HICON), ("tip", w.WCHAR * 128),
                        ("state", w.DWORD), ("mask", w.DWORD), ("info", w.WCHAR * 256), ("version", w.UINT), ("title", w.WCHAR * 64), ("info_flags", w.DWORD),
                        ("guid", c.c_byte * 16), ("balloon", w.HICON)]

        def api(dll, name, result, *args):
            f = getattr(dll, name)
            f.restype, f.argtypes = result, args
            return f
        instance = api(kernel, "GetModuleHandleW", w.HMODULE, w.LPCWSTR)(None)
        default = api(user, "DefWindowProcW", LRESULT, w.HWND, w.UINT, w.WPARAM, w.LPARAM)
        register = api(user, "RegisterClassW", w.ATOM, c.POINTER(Class))
        create = api(user, "CreateWindowExW", w.HWND, w.DWORD, w.LPCWSTR, w.LPCWSTR, w.DWORD, c.c_int, c.c_int, c.c_int, c.c_int, w.HWND, w.HMENU, w.HINSTANCE, w.LPVOID)
        make_icon = api(user, "CreateIconFromResourceEx", w.HICON, c.c_char_p, w.DWORD, w.BOOL, w.DWORD, c.c_int, c.c_int, w.UINT)
        new_menu, end_menu = api(user, "CreatePopupMenu", w.HMENU), api(user, "DestroyMenu", w.BOOL, w.HMENU)
        add = api(user, "AppendMenuW", w.BOOL, w.HMENU, w.UINT, c.c_size_t, w.LPCWSTR)
        track = api(user, "TrackPopupMenu", c.c_int, w.HMENU, w.UINT, c.c_int, c.c_int, c.c_int, w.HWND, w.LPVOID)
        front, where = api(user, "SetForegroundWindow", w.BOOL, w.HWND), api(user, "GetCursorPos", w.BOOL, c.POINTER(w.POINT))
        self.post = api(user, "PostMessageW", w.BOOL, w.HWND, w.UINT, w.WPARAM, w.LPARAM)
        end_window, end_loop = api(user, "DestroyWindow", w.BOOL, w.HWND), api(user, "PostQuitMessage", None, c.c_int)
        get, send = api(user, "GetMessageW", c.c_int, c.POINTER(w.MSG), w.HWND, w.UINT, w.UINT), api(user, "DispatchMessageW", LRESULT, c.POINTER(w.MSG))
        notify = api(shell, "Shell_NotifyIconW", w.BOOL, w.DWORD, c.POINTER(Data))
        restarted = api(user, "RegisterWindowMessageW", w.UINT, w.LPCWSTR)("TaskbarCreated")
        CLICK, DESTROY, CLOSE, LEFT, RIGHT = 0x8001, 0x0002, 0x0010, 0x0202, 0x0205

        def choose(hwnd):
            m, p = new_menu(), w.POINT()
            add(m, 0, 1, "Open")
            add(m, 0, 2, "Exit")
            where(c.byref(p))
            front(hwnd)  # otherwise the menu stays open when you click elsewhere
            n = track(m, 0x0100 | 0x0002, p.x, p.y, 0, hwnd, None)
            end_menu(m)
            {1: self.opened, 2: self.leave}.get(n, lambda: None)()

        def proc(hwnd, message, wp, lp):
            if message == CLICK:
                if lp == LEFT:
                    self.opened()
                elif lp == RIGHT:
                    choose(hwnd)
                return 0
            if message == restarted:
                self.here = bool(notify(0, c.byref(data)))
            elif message == DESTROY:
                notify(2, c.byref(data))
                end_loop(0)
                return 0
            return default(hwnd, message, wp, lp)
        kind = Class(proc=PROC(proc), instance=instance, name="SubcontractorTray")
        data = Data(size=c.sizeof(Data), id=1, flags=1 | 2 | 4, message=CLICK, tip="Subcontractor")
        if not register(c.byref(kind)):
            raise c.WinError(c.get_last_error())
        self.hwnd = data.hwnd = create(0, "SubcontractorTray", "Subcontractor tray", 0, 0, 0, 0, 0, None, None, instance, None)
        if not self.hwnd:
            raise c.WinError(c.get_last_error())
        raw = png(32)
        data.icon = make_icon(raw, len(raw), True, 0x00030000, 32, 32, 0)
        self.here, self.settled = bool(notify(0, c.byref(data))), True
        m = w.MSG()
        while get(c.byref(m), None, 0, 0) > 0:
            send(c.byref(m))

    def close(self):
        if getattr(self, "hwnd", None):
            self.post(self.hwnd, 0x0010, 0, 0)
            time.sleep(0.2)  # the icon is removed in the tray's thread


class Window:
    """Has the same say, digits, sure and fail as Tell in the bridge."""

    def __init__(self, notes, show_file, hidden=False):
        self.notes, self.show_file = notes, show_file
        self.game = self.agent = None
        self.said, self.number, self.question, self.failed = "Starting.", None, None, None
        self.actions, self.leaving, self.asking, self.alarm = queue.Queue(), False, False, False
        self.drawn, self.missing = None, 0
        if os.name == "nt":
            try:
                import ctypes
                ctypes.windll.shcore.SetProcessDpiAwareness(1)
            except (AttributeError, OSError):
                pass
        self.root = r = tk.Tk(className="Subcontractor")
        r.withdraw()
        r.title("Subcontractor")
        r.configure(bg=BACK, padx=22, pady=18)
        r.resizable(False, False)
        self.icon = tk.PhotoImage(data=png(64))
        r.iconphoto(True, self.icon)
        r.protocol("WM_DELETE_WINDOW", self.hide)
        top = tk.Frame(r, bg=BACK)
        top.pack(fill="x")
        self.dot = tk.Label(top, text="●", bg=BACK, fg=DIM, font=("TkDefaultFont", 14))
        self.dot.pack(side="left", padx=(0, 8))
        self.head = tk.Label(top, bg=BACK, fg=TEXT, font=("TkDefaultFont", 15, "bold"), anchor="w")
        self.head.pack(side="left")
        self.big = tk.Label(r, bg=PANEL, fg=GOLD, font=("TkFixedFont", 34, "bold"), pady=8)
        wide = r.winfo_fpixels("1i") * 3.6
        self.text = tk.Label(r, bg=BACK, fg=DIM, font=("TkDefaultFont", 11), anchor="nw", justify="left", wraplength=wide, height=4)
        self.text.pack(fill="x", pady=(12, 12))
        tk.Frame(r, bg=BACK, width=int(wide), height=0).pack()
        self.row = tk.Frame(r, bg=BACK, height=1)
        self.row.pack(fill="x")

        def button(text, command, main=False):
            return tk.Button(self.row, text=text, command=command, relief="flat", bd=0, highlightthickness=2, highlightbackground=BACK, highlightcolor=TEXT, padx=18, pady=6,
                             bg=BLUE if main else PANEL, fg=BACK if main else TEXT, activebackground=TEXT, activeforeground=BACK, disabledforeground=DIM, font=("TkDefaultFont", 11, "bold"))
        self.buttons = {"stop": button("Stop", self.stop, True), "yes": button("Yes, the same", lambda: self.reply(True), True), "no": button("No", lambda: self.reply(False)),
                        "exit": button("Exit", self.leave)}
        kind = LinuxTray if sys.platform == "linux" else WindowsTray if os.name == "nt" else Tray
        self.tray = kind(lambda: self.actions.put(self.show), lambda: self.actions.put(self.leave))
        if not hidden:
            self.show()
        self.hidden = hidden

    # ---- called by the bridge, from its own thread ----

    def say(self, text):
        print(text, flush=True)
        self.said = text
        warning = text.startswith("WARNING")
        self.alarm = self.alarm or warning
        if self.notes.note or warning:
            self.notes.popup(text, 6000)  # also takes the place of the digits
            self.notes.note = None

    def digits(self, text):
        self.number = text
        if text:
            # The one thing that also gets a notification: a desktop can keep a window below a full-screen game.
            self.notes.digits(text)

    def sure(self, text):
        q = [text, threading.Event(), False]
        self.question = q
        q[1].wait(300)
        self.question = None
        return q[2]

    # ---- in the window's thread ----

    def run(self, work, game, agent):
        """Shows the window until the player exits. work runs in its own thread."""
        self.game, self.agent = game, agent

        def guard():
            try:
                work()
            except SystemExit as e:
                self.failed = str(e.code)
            except Exception as e:
                self.failed = f"Subcontractor has stopped: {type(e).__name__}: {e}"
        threading.Thread(target=guard, daemon=True).start()
        self.loop()

    def fail(self, text):
        """It cannot start. Shows why until the player closes the window."""
        print(text, flush=True)
        self.failed = text
        self.loop()

    def loop(self):
        self.tick()
        try:
            self.root.mainloop()
        finally:
            self.tray.close()

    def tick(self):
        if self.leaving:
            return self.root.destroy()
        self.root.after(200, self.tick)  # first, so that it goes on while a question is open
        if os.path.exists(self.show_file):  # the icon was opened a second time
            try:
                os.unlink(self.show_file)
            except OSError:
                pass
            self.actions.put(self.show)
        if self.tray.here or not self.tray.settled:
            self.missing = 0
        else:
            self.missing += 1
        if self.missing == 25 and self.root.state() == "withdrawn":
            self.root.iconify()  # no tray icon for 5 seconds: do not stay out of reach
        view = self.view()
        if view != self.drawn:
            fresh = view[2] and (not self.drawn or view[2:4] != self.drawn[2:4]) or self.failed and not (self.drawn and self.drawn[4])
            self.draw(*view[:4], view[5])
            self.drawn = view
            if fresh:
                self.show()
        if self.alarm:
            self.alarm = False
            self.show()
        while not self.actions.empty():
            self.actions.get()()

    def view(self):
        """Title, text, digits, buttons, failed, colour."""
        leave = ("exit",) if self.missing >= 25 or self.failed else ()
        q, number, jobs = self.question, self.number, list(self.agent.open) if self.agent else []
        if self.failed:
            return "Not running", self.failed, None, leave, True, GOLD
        if q:
            return "Compare the digits", "Did the game show these digits when you clicked Allow?", q[0], ("yes", "no") + leave, False, GOLD
        if number:
            return "Compare the digits", "Click Allow in the game only if it shows the same digits. If not, click No.", number, leave, False, GOLD
        if jobs:
            job = jobs[0]
            what = " ".join(job.shown.split())
            room = 70 if len(jobs) > 1 else 110
            what = what if len(what) <= room else what[:room - 1] + "…"
            more = f"\n{len(jobs) - 1} more waiting" if len(jobs) > 1 else ""
            return "Stopping" if job.stopped else "Working", f"{what}\n{'Now: ' + self.agent.doing if self.agent.doing else 'Thinking'}{more}", None, ("stop",) + leave, False, BLUE
        if self.game and self.game.session:
            return "Connected", "Type your prompt in the Agent window in the game.", None, leave, False, "#7be0a0"
        return "Waiting for the game", self.said, None, leave, False, DIM

    def draw(self, head, text, number, buttons, colour):
        self.head["text"], self.text["text"], self.dot["fg"] = head, text, colour
        if number:
            self.big["text"] = number
            self.big.pack(fill="x", pady=(14, 0), before=self.text)
        else:
            self.big.pack_forget()
        for name, b in self.buttons.items():
            b.pack_forget()
        for name in buttons:
            self.buttons[name].pack(side="right" if name == "exit" else "left", padx=(0, 8))
        self.row["height"] = 1
        self.buttons["stop"]["state"] = "disabled" if head == "Stopping" else "normal"
        self.root.attributes("-topmost", bool(number))

    def show(self):
        self.root.withdraw()  # a new window may come to the front, an old one often may not
        self.root.deiconify()
        self.root.lift()

    def hide(self):
        """The close button. The bridge goes on; Exit is in the tray icon's menu."""
        if self.failed:
            self.leaving = True
        elif self.tray.here:
            self.root.withdraw()
        else:
            self.root.iconify()

    def stop(self):
        threading.Thread(target=self.agent.stop, daemon=True).start()

    def reply(self, yes):
        if self.question:
            self.question[2] = yes
            self.question[1].set()

    def leave(self):
        if self.asking:
            return
        if self.agent and self.agent.open and not self.failed:
            self.asking = True
            self.show()
            try:
                if not messagebox.askyesno("Subcontractor", "The agent is still working. Stop it and exit?", default="no", parent=self.root):
                    return
            except tk.TclError:
                return  # the window was closed from outside
            finally:
                self.asking = False
        self.leaving = True
