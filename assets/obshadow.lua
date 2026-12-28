-- sorts clips by game, plays a sound, takes commands from the overlay
local obs = obslua
local ffi = require("ffi")

ffi.cdef [[
typedef struct { long left, top, right, bottom; } OBSHADOW_RECT;
typedef struct { unsigned long size; OBSHADOW_RECT monitor; OBSHADOW_RECT work; unsigned long flags; } OBSHADOW_MONITORINFO;
typedef int (*OBSHADOW_ENUM)(void *, intptr_t);
int MultiByteToWideChar(unsigned int, unsigned long, const char *, int, wchar_t *, int);
int WideCharToMultiByte(unsigned int, unsigned long, const wchar_t *, int, char *, int, const char *, int *);
int PlaySoundW(const wchar_t *, void *, unsigned long);
void *GetForegroundWindow(void);
int InternalGetWindowText(void *, wchar_t *, int);
int GetWindowRect(void *, OBSHADOW_RECT *);
void *MonitorFromWindow(void *, unsigned long);
int GetMonitorInfoW(void *, OBSHADOW_MONITORINFO *);
int EnumWindows(OBSHADOW_ENUM, intptr_t);
unsigned long GetWindowThreadProcessId(void *, unsigned long *);
unsigned long GetCurrentProcessId(void);
int PostMessageW(void *, unsigned int, uintptr_t, intptr_t);
int IsWindowVisible(void *);
void *CreateFileW(const wchar_t *, unsigned long, unsigned long, void *, unsigned long, unsigned long, void *);
int ReadFile(void *, void *, unsigned long, unsigned long *, void *);
int GetFileSizeEx(void *, int64_t *);
int CloseHandle(void *);
]]

local winmm = ffi.load("winmm")

local CP_UTF8 = 65001
-- async, no fallback beep, from memory
local SND_MEMORY_ASYNC = 0x0007
local GENERIC_READ = 0x80000000
local FILE_SHARE_READ = 0x1
local OPEN_EXISTING = 3
local MAX_SOUND_BYTES = 4 * 1024 * 1024
local SOUND_MATCH_NS = 60 * 1000000000
local MONITOR_NEAREST = 2
local WM_CLOSE = 0x0010
local SCENE = "Clips"
local GAME_SOURCE = "Game"
local DESKTOP_SOURCE = "Desktop"
local DESKTOP_FOLDER = "Desktop"
local COMMAND_MS = 200
local QUIT_RETRY_MS = 1000
local QUIT_POPUP_TRIES = 5
local MIC_CHANNEL = 3
local LEVEL_FILTER = "Level"
local RECORD_PATH_WAIT_MS = 10000
local MOVE_WAIT_MS = 120000
local OUTPUT_SECTION = "AdvOut"
local OUTPUT_PATH_KEY = "RecFilePath"

local capture_game = true
local sort_by_game = true
local saved_sound = nil
local failed_sound = nil
local save_hotkey = nil
-- saves whose sound already played when the key was pressed, so the finished save stays quiet
local early_sounds = 0
local early_since = 0
local recordings_dir = ""
local stretch_narrow = true
local applied_bounds = nil
-- 16:10 and narrower: 4:3 and 5:4 stretched res in cs2 and the like. widescreen games are never stretched
local NARROW_ASPECT = 1.61
local WIDE_CANVAS_ASPECT = 1.8

local game = nil
local connected = false
local desktop_visible = true
local applied_visible = nil
local status_dirty = true
local quitting = false
local quit_wait = 0
local quit_tries = 0
local sound_file = nil
local command_file = nil
local status_file = nil
local levels_file = nil
local levels_pending = true
local record_started = 0
local record_game = nil
local shot_game = nil
local clips_path = nil
local record_path_wait = 0
local last_mic = nil
local moves = {}

local function wide(text)
    local size = ffi.C.MultiByteToWideChar(CP_UTF8, 0, text, -1, nil, 0)
    local buffer = ffi.new("wchar_t[?]", size)
    ffi.C.MultiByteToWideChar(CP_UTF8, 0, text, -1, buffer, size)
    return buffer
end

-- this one never messages the window, so it can't deadlock against a closing obs
local function window_title(window)
    local buffer = ffi.new("wchar_t[256]")
    local length = ffi.C.InternalGetWindowText(window, buffer, 256)
    if length <= 0 then
        return ""
    end
    local size = ffi.C.WideCharToMultiByte(CP_UTF8, 0, buffer, length, nil, 0, nil, nil)
    local text = ffi.new("char[?]", size)
    ffi.C.WideCharToMultiByte(CP_UTF8, 0, buffer, length, text, size, nil, nil)
    return ffi.string(text, size)
end

local function clean_name(name)
    name = name:gsub('[<>:"/\\|?*%c]', "")
    if #name > 80 then
        name = name:sub(1, 80):gsub("[\128-\255]+$", "")
    end
    -- trimmed after cutting, so a cut can't leave a trailing space windows drops from the folder name
    name = name:gsub("^[%s%.]+", "")
    name = name:gsub("[%s%.]+$", "")
    if name == "" then
        return nil
    end
    return name
end

-- titles like "game v1.2.3 id=abc" change every launch so i use the exe for those
local function game_name(title, exe)
    local short = title:match("^(.-)%s+[-|:]%s") or title
    if short ~= "" and not short:find("%d+%.%d+") then
        local name = clean_name(short)
        if name then
            return name
        end
    end
    return clean_name((exe:gsub("%.[eE][xX][eE]$", "")))
end

-- only reads the window title so desktop capture never opens the game process
local function foreground_game()
    local window = ffi.C.GetForegroundWindow()
    if window == nil then
        return nil
    end
    local rect = ffi.new("OBSHADOW_RECT")
    local info = ffi.new("OBSHADOW_MONITORINFO")
    info.size = ffi.sizeof(info)
    local monitor = ffi.C.MonitorFromWindow(window, MONITOR_NEAREST)
    if ffi.C.GetWindowRect(window, rect) == 0 or ffi.C.GetMonitorInfoW(monitor, info) == 0 then
        return nil
    end
    local fills = rect.left <= info.monitor.left and rect.top <= info.monitor.top
        and rect.right >= info.monitor.right and rect.bottom >= info.monitor.bottom
    if not fills then
        return nil
    end
    local title = window_title(window)
    if title == "Program Manager" then
        return nil
    end
    return game_name(title, "")
end

local function mic_state()
    local source = obs.obs_get_output_source(MIC_CHANNEL)
    if source == nil then
        return "none"
    end
    local muted = obs.obs_source_muted(source)
    obs.obs_source_release(source)
    return muted and "off" or "on"
end

-- written beside it and swapped in where obs offers that, so the app never reads half a file
local function write_status_file(text)
    if obs.os_quick_write_utf8_file_safe ~= nil then
        obs.os_quick_write_utf8_file_safe(status_file, text, #text, false, "tmp", nil)
    else
        obs.os_quick_write_utf8_file(status_file, text, #text, false)
    end
end

local function write_status()
    local replay = obs.obs_frontend_replay_buffer_active() and "on" or "off"
    local recording = obs.obs_frontend_recording_active() and "on" or "off"
    last_mic = mic_state()
    local text = "script=on\nreplay=" .. replay
        .. "\nrecording=" .. recording
        .. "\nrecordstart=" .. record_started
        .. "\nmic=" .. last_mic
        .. "\ngame=" .. (game or "") .. "\n"
    write_status_file(text)
end

local function on_hooked(data)
    local title = obs.calldata_string(data, "title") or ""
    local exe = obs.calldata_string(data, "executable") or ""
    game = game_name(title, exe)
    desktop_visible = false
    status_dirty = true
end

local function on_unhooked(data)
    game = nil
    desktop_visible = true
    status_dirty = true
end

local function connect_game_source()
    local source = obs.obs_get_source_by_name(GAME_SOURCE)
    if source == nil then
        return false
    end
    local handler = obs.obs_source_get_signal_handler(source)
    obs.signal_handler_connect(handler, "hooked", on_hooked)
    obs.signal_handler_connect(handler, "unhooked", on_unhooked)
    obs.obs_source_release(source)
    return true
end

-- a narrow game fills the frame like it does on the monitor, instead of sitting between black bars.
-- checked on the command timer, so it costs one size lookup every 200 ms
local function apply_game_bounds()
    local source = obs.obs_get_source_by_name(GAME_SOURCE)
    if source == nil then
        return
    end
    local width = obs.obs_source_get_width(source)
    local height = obs.obs_source_get_height(source)
    obs.obs_source_release(source)
    if width == 0 or height == 0 then
        return
    end

    local scene_source = obs.obs_get_source_by_name(SCENE)
    if scene_source == nil then
        return
    end
    local scene = obs.obs_scene_from_source(scene_source)
    local item = obs.obs_scene_find_source(scene, GAME_SOURCE)
    if item ~= nil then
        local bounds = obs.vec2()
        obs.obs_sceneitem_get_bounds(item, bounds)
        local game_aspect = width / height
        local canvas_aspect = bounds.y > 0 and bounds.x / bounds.y or 0
        -- an ultrawide canvas would turn a stretched game into a funhouse mirror, so only 16:9 and 16:10 canvases stretch
        local stretch = stretch_narrow and game_aspect <= NARROW_ASPECT and canvas_aspect <= WIDE_CANVAS_ASPECT
            and game_aspect < canvas_aspect - 0.01
        local wanted = stretch and obs.OBS_BOUNDS_STRETCH or obs.OBS_BOUNDS_SCALE_INNER
        if wanted ~= applied_bounds then
            obs.obs_sceneitem_set_bounds_type(item, wanted)
            applied_bounds = wanted
        end
    end
    obs.obs_source_release(scene_source)
end

local function apply_desktop_visible()
    local source = obs.obs_get_source_by_name(SCENE)
    if source == nil then
        return false
    end
    local scene = obs.obs_scene_from_source(source)
    local item = obs.obs_scene_find_source(scene, DESKTOP_SOURCE)
    if item ~= nil then
        obs.obs_sceneitem_set_visible(item, desktop_visible)
    end
    obs.obs_source_release(source)
    return true
end

local function move_into_game_folder(path, folder, prefix)
    if not sort_by_game or path == nil or path == "" then
        return
    end
    local dir, name = path:match("^(.*)[/\\]([^/\\]+)$")
    if dir == nil then
        return
    end
    local stamp = name:gsub("^" .. prefix .. "%s*", "")
    local target_dir = dir .. "/" .. folder
    obs.os_mkdirs(target_dir)
    moves[#moves + 1] = { path = path, target = target_dir .. "/" .. folder .. " " .. stamp, wait = 0 }
end

-- obs says a recording stopped while it's still finishing the file, so this keeps trying
local function run_moves()
    for index = #moves, 1, -1 do
        local move = moves[index]
        move.wait = move.wait + COMMAND_MS
        if obs.os_rename(move.path, move.target) == 0 then
            table.remove(moves, index)
        elseif move.wait >= MOVE_WAIT_MS then
            obs.script_log(obs.LOG_WARNING, "couldn't move file to " .. move.target)
            table.remove(moves, index)
        end
    end
end

-- read once into memory, so playing never waits on the disk, which is busy writing the clip right then
local function read_sound(path)
    local handle = ffi.C.CreateFileW(wide(path), GENERIC_READ, FILE_SHARE_READ, nil, OPEN_EXISTING, 0, nil)
    if handle == ffi.cast("void *", -1) then
        return nil
    end
    local size = ffi.new("int64_t[1]")
    local buffer = nil
    if ffi.C.GetFileSizeEx(handle, size) ~= 0 and size[0] > 44 and size[0] < MAX_SOUND_BYTES then
        local count = tonumber(size[0])
        buffer = ffi.new("uint8_t[?]", count)
        local read = ffi.new("unsigned long[1]")
        if ffi.C.ReadFile(handle, buffer, count, read, nil) == 0 or read[0] ~= count then
            buffer = nil
        end
    end
    ffi.C.CloseHandle(handle)
    return buffer
end

local function load_sounds()
    -- a sound still playing reads from the old buffer, so it stops before that buffer goes
    winmm.PlaySoundW(nil, nil, 0)
    saved_sound = read_sound(sound_file)
    failed_sound = read_sound(script_path() .. "failed.wav")
end

local function play(buffer)
    if buffer ~= nil then
        winmm.PlaySoundW(ffi.cast("const wchar_t *", buffer), nil, SND_MEMORY_ASYNC)
    end
end

local function play_sound()
    play(saved_sound)
end

-- the sound plays the moment a save is asked for. obs only reports the save once the whole clip is on disk,
-- which can take a second or more for a long clip
local function save_requested()
    if obs.obs_frontend_replay_buffer_active() then
        early_sounds = early_sounds + 1
        early_since = obs.os_gettime_ns()
        play(saved_sound)
    else
        play(failed_sound)
    end
end

local function on_save_hotkey(pressed)
    if pressed then
        save_requested()
    end
end

local function restore_clips_path()
    if clips_path ~= nil then
        obs.config_set_string(obs.obs_frontend_get_profile_config(), OUTPUT_SECTION, OUTPUT_PATH_KEY, clips_path)
        clips_path = nil
    end
end

-- replays and recordings share one obs path, so i only point it at recordings while one starts
local function start_recording()
    if obs.obs_frontend_recording_active() then
        return
    end
    record_game = game or foreground_game()
    if recordings_dir ~= "" and clips_path == nil then
        local config = obs.obs_frontend_get_profile_config()
        clips_path = obs.config_get_string(config, OUTPUT_SECTION, OUTPUT_PATH_KEY)
        obs.os_mkdirs(recordings_dir)
        obs.config_set_string(config, OUTPUT_SECTION, OUTPUT_PATH_KEY, recordings_dir)
        record_path_wait = 0
    end
    play_sound()
    obs.obs_frontend_recording_start()
end

local function set_mic(on)
    local source = obs.obs_get_output_source(MIC_CHANNEL)
    if source ~= nil then
        obs.obs_source_set_muted(source, not on)
        obs.obs_source_release(source)
    end
    status_dirty = true
end

-- a setup from before levels existed has no level filter yet, so one gets added
local function set_level(name, db)
    local source = obs.obs_get_source_by_name(name)
    if source == nil then
        return
    end
    local settings = obs.obs_data_create()
    obs.obs_data_set_double(settings, "db", db)
    local filter = obs.obs_source_get_filter_by_name(source, LEVEL_FILTER)
    if filter ~= nil then
        obs.obs_source_update(filter, settings)
    else
        filter = obs.obs_source_create_private("gain_filter", LEVEL_FILTER, settings)
        if filter ~= nil then
            obs.obs_source_filter_add(source, filter)
        end
    end
    if filter ~= nil then
        obs.obs_source_release(filter)
    end
    obs.obs_data_release(settings)
    obs.obs_source_release(source)
end

-- each line is "db|source name", sources this setup doesn't have are skipped
local function apply_levels()
    if not obs.os_file_exists(levels_file) then
        return
    end
    local text = obs.os_quick_read_utf8_file(levels_file)
    if text == nil then
        return
    end
    for db, name in text:gmatch("(%-?%d+)|([^\r\n]+)") do
        set_level(name, tonumber(db))
    end
end

-- the timer can start before obs has loaded the sources, the mic slot is always filled once it has
local function apply_levels_when_loaded()
    local mic = obs.obs_get_output_source(MIC_CHANNEL)
    levels_pending = mic == nil
    if mic ~= nil then
        obs.obs_source_release(mic)
        apply_levels()
    end
end

local function on_event(event)
    if event == obs.OBS_FRONTEND_EVENT_REPLAY_BUFFER_SAVED then
        move_into_game_folder(obs.obs_frontend_get_last_replay(), game or foreground_game() or DESKTOP_FOLDER, "Replay")
        if early_sounds > 0 and obs.os_gettime_ns() - early_since < SOUND_MATCH_NS then
            early_sounds = early_sounds - 1
        else
            early_sounds = 0
            play_sound()
        end
    elseif event == obs.OBS_FRONTEND_EVENT_REPLAY_BUFFER_STARTED
        or event == obs.OBS_FRONTEND_EVENT_REPLAY_BUFFER_STOPPED then
        status_dirty = true
    elseif event == obs.OBS_FRONTEND_EVENT_RECORDING_STARTED then
        -- the start sound already played when the start was asked for, before the file opened, so it isn't in it
        restore_clips_path()
        record_started = os.time()
        status_dirty = true
    elseif event == obs.OBS_FRONTEND_EVENT_RECORDING_STOPPED then
        restore_clips_path()
        move_into_game_folder(obs.obs_frontend_get_last_recording(), record_game or game or foreground_game() or DESKTOP_FOLDER, "")
        record_started = 0
        record_game = nil
        status_dirty = true
        play_sound()
    elseif event == obs.OBS_FRONTEND_EVENT_SCREENSHOT_TAKEN then
        move_into_game_folder(obs.obs_frontend_get_last_screenshot(), shot_game or DESKTOP_FOLDER, "Screenshot")
        shot_game = nil
        play_sound()
    end
end

-- a hidden tray window can't be closed from a non admin app, so obs closes itself
-- popups go first, closing the main window while one is up can hang obs on its way out
local function quit_obs()
    local me = ffi.C.GetCurrentProcessId()
    local main = {}
    local popups = {}
    local callback = ffi.cast("OBSHADOW_ENUM", function(window, param)
        local id = ffi.new("unsigned long[1]")
        ffi.C.GetWindowThreadProcessId(window, id)
        if id[0] == me then
            local title = window_title(window)
            if title:match("^OBS %d") then
                main[#main + 1] = window
            elseif title ~= "" and ffi.C.IsWindowVisible(window) ~= 0 then
                popups[#popups + 1] = window
            end
        end
        return 1
    end)
    ffi.C.EnumWindows(callback, 0)
    callback:free()

    quit_tries = quit_tries + 1
    local targets = main
    if #popups > 0 and quit_tries <= QUIT_POPUP_TRIES then
        targets = popups
    end
    for _, window in ipairs(targets) do
        ffi.C.PostMessageW(window, WM_CLOSE, 0, 0)
    end
end
jit.off(quit_obs, true)

local function check_commands()
    -- the mic can also change from inside obs itself
    if status_dirty or mic_state() ~= last_mic then
        status_dirty = false
        write_status()
    end
    if capture_game and game ~= nil then
        apply_game_bounds()
    end
    run_moves()
    if levels_pending then
        apply_levels_when_loaded()
    end
    -- a recording that never starts sends no event, and replays still need their own folder back
    if clips_path ~= nil then
        record_path_wait = record_path_wait + COMMAND_MS
        if record_path_wait >= RECORD_PATH_WAIT_MS then
            restore_clips_path()
        end
    end
    -- the first close can get eaten by a popup, so i keep asking until obs is gone
    if quitting then
        quit_wait = quit_wait + COMMAND_MS
        if quit_wait >= QUIT_RETRY_MS then
            quit_wait = 0
            quit_obs()
        end
    end
    if not obs.os_file_exists(command_file) then
        return
    end
    local text = obs.os_quick_read_utf8_file(command_file)
    obs.os_unlink(command_file)
    local command = text and text:match("(%a+)")
    if command == "start" then
        obs.obs_frontend_replay_buffer_start()
    elseif command == "stop" then
        obs.obs_frontend_replay_buffer_stop()
    elseif command == "save" then
        save_requested()
        obs.obs_frontend_replay_buffer_save()
    elseif command == "sound" then
        load_sounds()
    elseif command == "recordstart" then
        start_recording()
    elseif command == "recordstop" then
        obs.obs_frontend_recording_stop()
    elseif command == "screenshot" then
        shot_game = game or foreground_game()
        obs.obs_frontend_take_screenshot()
    elseif command == "micon" then
        set_mic(true)
    elseif command == "micoff" then
        set_mic(false)
    elseif command == "levels" then
        apply_levels_when_loaded()
    elseif command == "quit" then
        quitting = true
        quit_obs()
    end
end

function script_description()
    return "Sorts clips by game, plays a sound when one saves, and takes commands from the OBShadow overlay."
end

function script_defaults(settings)
    obs.obs_data_set_default_bool(settings, "capture_game", true)
    obs.obs_data_set_default_bool(settings, "sort_by_game", true)
    obs.obs_data_set_default_string(settings, "recordings_dir", "")
    obs.obs_data_set_default_bool(settings, "stretch_narrow", true)
end

function script_load(settings)
    capture_game = obs.obs_data_get_bool(settings, "capture_game")
    sort_by_game = obs.obs_data_get_bool(settings, "sort_by_game")
    recordings_dir = obs.obs_data_get_string(settings, "recordings_dir")
    stretch_narrow = obs.obs_data_get_bool(settings, "stretch_narrow")

    sound_file = script_path() .. "saved.wav"
    command_file = script_path() .. "command.txt"
    status_file = script_path() .. "status.txt"
    levels_file = script_path() .. "levels.txt"
    load_sounds()

    -- bound to the same keys as obs's own save hotkey. obs runs both: this one only plays the sound,
    -- so saving still works even if the script is off
    save_hotkey = obs.obs_hotkey_register_frontend("obshadow.save_sound", "OBShadow: clip sound", on_save_hotkey)
    local bindings = obs.obs_data_get_array(settings, "save_sound_hotkey")
    obs.obs_hotkey_load(save_hotkey, bindings)
    obs.obs_data_array_release(bindings)

    obs.obs_frontend_add_event_callback(on_event)
    obs.timer_add(check_commands, COMMAND_MS)
end

function script_save(settings)
    if save_hotkey ~= nil then
        local bindings = obs.obs_hotkey_save(save_hotkey)
        obs.obs_data_set_array(settings, "save_sound_hotkey", bindings)
        obs.obs_data_array_release(bindings)
    end
end

function script_unload()
    -- the sound buffers are freed with the script, so playback stops first
    winmm.PlaySoundW(nil, nil, 0)
    restore_clips_path()
    local text = "script=off\nreplay=off\nrecording=off\nrecordstart=0\nmic=none\ngame=\n"
    write_status_file(text)
end

function script_tick(seconds)
    if not capture_game then
        return
    end
    if not connected then
        connected = connect_game_source()
    end
    if applied_visible ~= desktop_visible and apply_desktop_visible() then
        applied_visible = desktop_visible
    end
end
