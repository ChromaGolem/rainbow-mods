"""Stand-ins for the parts of The Sims 4's Python the library touches, shaped like the game's own
modules (sims4.log, sims4.commands, sims4.localization, sims4.common, ui.ui_dialog, zone,
services) and the Sims 4 Community Library's exception handler. install() puts them in
sys.modules; the tests then drive them like the game would."""

import enum
import sys
import types

LOGGED = []       # (group, message) the game's own exception logging received
DIALOGS = []      # dialogs shown, newest last
COMMANDS = {}
OUTPUT = []


def _mod(name, **attrs):
    module = types.ModuleType(name)
    module.__dict__.update(attrs)
    sys.modules[name] = module
    parent, _, child = name.rpartition(".")
    if parent:
        setattr(sys.modules[parent], child, module)
    return module


# sims4.log, as in the game: a module function and a Logger whose method calls it
def exception(group, message, *args, exc=None, log_current_callstack=True, level=None, owner=None, trigger_breakpoint=False):
    LOGGED.append((group, message % args if args else message))


class Logger:
    def __init__(self, group, default_owner=None):
        self.group = group
        self.default_owner = default_owner

    def exception(self, message, *args, exc=None, log_current_callstack=True, level=None, owner=None, trigger_breakpoint=False):
        sys.modules["sims4.log"].exception(self.group, message, *args, exc=exc, owner=owner or self.default_owner)

    def error(self, message, *args, **kwargs):
        pass


class CommandType(enum.Enum):
    Live = 4
    Cheat = 2


def Command(name, command_type=None):
    def deco(fn):
        COMMANDS[name] = fn
        return fn
    return deco


class Pack(enum.Enum):
    BASE_GAME = 0
    EP01 = 1
    GP04 = 2
    SP13 = 3


class Dialog:
    def __init__(self, owner, title=None, text=None, text_ok=None, text_cancel=None):
        self.owner, self.title, self.text = owner, title(), text()
        self.ok, self.cancel = text_ok(), text_cancel()
        self.listeners = []
        self.accepted = False

    def add_listener(self, fn):
        self.listeners.append(fn)

    def show_dialog(self):
        DIALOGS.append(self)

    def press(self, accepted):
        self.accepted = accepted
        for fn in self.listeners:
            fn(self)


class _Factory:
    def default(self, owner, **kwargs):
        return Dialog(owner, **kwargs)


class UiDialogOkCancel:
    @staticmethod
    def TunableFactory():
        return _Factory()


class Zone:
    def on_loading_screen_animation_finished(self):
        return "loaded"


class CommonExceptionHandler:
    LOGGED = []

    @staticmethod
    def log_exception(mod_identity, exception_message, exception=None, custom_file_path=None):
        CommonExceptionHandler.LOGGED.append(exception_message)
        return True


def install():
    for name in list(sys.modules):
        if name.split(".")[0] in ("sims4", "ui", "zone", "services", "sims4communitylib"):
            del sys.modules[name]
    LOGGED.clear()
    DIALOGS.clear()
    COMMANDS.clear()
    _mod("sims4")
    _mod("sims4.log", exception=exception, Logger=Logger)
    _mod("sims4.commands", Command=Command, CommandType=CommandType, CheatOutput=lambda conn: OUTPUT.append)
    _mod("sims4.localization", LocalizationHelperTuning=types.SimpleNamespace(get_raw_text=lambda text: text))
    _mod("sims4.common", get_available_packs=lambda: [Pack.BASE_GAME, Pack.EP01, Pack.GP04])
    _mod("ui")
    _mod("ui.ui_dialog", UiDialogOkCancel=UiDialogOkCancel)
    # fresh classes each time, since the library wraps their methods (once per game run)
    _mod("zone", Zone=type("Zone", (Zone,), {"on_loading_screen_animation_finished": Zone.on_loading_screen_animation_finished}))
    _mod("services", active_sim_info=lambda: "active sim")
    _mod("sims4communitylib")
    _mod("sims4communitylib.exceptions")
    handler = type("CommonExceptionHandler", (), {"LOGGED": CommonExceptionHandler.LOGGED,
                                                  "log_exception": CommonExceptionHandler.__dict__["log_exception"]})
    _mod("sims4communitylib.exceptions.common_exceptions_handler", CommonExceptionHandler=handler)
