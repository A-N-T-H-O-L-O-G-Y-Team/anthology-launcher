-- Lua 5.1 lifecycle harness: execute the shipped bridge with minimal engine callback fixtures.
local source = assert(arg[1], "bridge script path required")
local passed = 0
local function fixture(data)
    local state = { data=data, callbacks={}, calls={}, logs={}, registrations=0, opens=0, reads=0, ready=true, live=true }
    local env = setmetatable({}, {__index=_G})
    env.db = {}
    env.RegisterScriptCallback = function(name, callback)
        assert(not state.callbacks[name], "duplicate callback registration")
        state.callbacks[name] = callback
        state.registrations = state.registrations + 1
    end
    env.getFS = function() return { update_path=function(_, alias, file)
        assert(alias == "$app_data_root$" and file == "anthology_preset_session.ltx")
        return "fixture/" .. file
    end } end
    env.io = { open=function(path, mode)
        assert(path == "fixture/anthology_preset_session.ltx" and mode == "rb")
        state.opens = state.opens + 1
        if state.data == nil then return nil end
        return { read=function(_, limit) state.reads=state.reads+1; return state.data:sub(1,limit) end, close=function() end }
    end }
    env.alife = function() return state.ready and {} or nil end
    env.printf = function(format, text) state.logs[#state.logs+1] = text end
    env.get_console = function() return {execute=function(_, command)
        if command == state.failCommand then error("simulated command error") end
        state.calls[#state.calls+1] = command
        if state.onExecute then state.onExecute(command) end
    end} end
    local chunk = assert(loadfile(source))
    setfenv(chunk, env); chunk()
    state.env = env
    env.on_game_start(); env.on_game_start()
    assert(state.registrations == 3)
    function state.spawn()
        local actor={alive=function() return state.live end}
        local binder={object=actor}
        env.db.actor=actor
        state.callbacks.actor_on_first_update(binder)
        return binder
    end
    function state.tick(binder, count)
        for _=1,(count or 1) do state.callbacks.actor_on_update(binder, 16) end
    end
    return state
end
local function test(name, fn) fn(); passed=passed+1; print("PASS " .. name) end

test("main menu performs no commands or file IO", function()
    local f=fixture("g_god on"); assert(#f.calls==0 and f.opens==0)
    f.tick({object={}},100); assert(f.opens==0)
end)
test("waits for live actor and ready world beyond first update", function()
    local f=fixture("g_god on\r\ng_unlimitedammo on\r\n"); local b=f.spawn()
    f.tick(b); assert(#f.calls==0)
    f.ready=false; f.tick(b,4); assert(f.opens==0)
    f.ready=true; f.live=false; f.tick(b,4); assert(f.opens==0)
    f.live=true; f.tick(b); assert(table.concat(f.calls,"|")=="g_god on|g_unlimitedammo on")
    local opens=f.opens; f.tick(b,1000); assert(#f.calls==2 and f.opens==opens)
end)
test("ordered batches of eight, no duplicate first-update execution", function()
    local lines={}; for i=1,19 do lines[i]="test_value "..i end
    local f=fixture(table.concat(lines,"\n")); local b=f.spawn()
    f.tick(b,2); assert(#f.calls==8); f.tick(b); assert(#f.calls==16); f.tick(b); assert(#f.calls==19)
    assert(table.concat(f.calls,"\n")==table.concat(lines,"\n"))
    f.callbacks.actor_on_first_update(b); f.tick(b,50); assert(#f.calls==19 and f.opens==1)
end)
test("save reload and level change each get one fresh execution", function()
    local f=fixture("test_value 1"); local b=f.spawn(); f.tick(b,2)
    for i=2,4 do
        f.callbacks.actor_on_net_destroy(b); b=f.spawn(); f.tick(b,20); assert(#f.calls==i)
    end
end)
test("unload cancels partially executed queue and ignores stale binder", function()
    local f=fixture(string.rep("test_value 1\n",20)); local old=f.spawn(); f.tick(old,2); assert(#f.calls==8)
    f.callbacks.actor_on_net_destroy(old); f.tick(old,20); assert(#f.calls==8)
    f.data="test_value 2"; local next=f.spawn(); f.tick(old,20); assert(#f.calls==8)
    f.tick(next,2); assert(#f.calls==9 and f.calls[9]=="test_value 2")
end)
test("command exception stops without retry", function()
    local f=fixture("ok 1\nbad 2\nok 3"); f.failCommand="bad 2"; local b=f.spawn(); f.tick(b,40)
    assert(#f.calls==1 and f.calls[1]=="ok 1" and #f.logs==1)
    f.callbacks.actor_on_first_update(b); f.tick(b,40); assert(#f.calls==1)
end)
test("reentrant unload cannot execute remaining commands", function()
    local f=fixture("ok 1\nok 2"); local b=f.spawn()
    f.onExecute=function() f.callbacks.actor_on_net_destroy(b) end
    f.tick(b,2); assert(#f.calls==1)
end)
test("commands are data, not interpolated Lua", function()
    local command='test_value "quotes" \\ path; _G.bridge_injection=true'
    local f=fixture(command); local b=f.spawn(); f.tick(b,2)
    assert(f.calls[1]==command and not _G.bridge_injection)
end)
test("legacy bytes and comments preserve order", function()
    local command="g_player_name "..string.char(216,243,240,224)
    local f=fixture(";note\r\n//comment\n\n"..command.."\r\n")
    local b=f.spawn(); f.tick(b,2); assert(#f.calls==1 and f.calls[1]==command)
end)
for _, invalid in ipairs({"cfg_load user", "CFG_LOAD other", "cfg_load_sound x", "quit", "exit", "start server(x)", "load save", "disconnect", "cfg_save", "cmd.exe /c x", "bad\0value", "x "..string.rep("a",1023), string.rep("ok 1\n",513), string.rep(" ",263169)}) do
    test("reject invalid list before first execution "..(#invalid < 40 and invalid:gsub("%z","[NUL]") or #invalid), function()
        local f=fixture("valid 1\n"..invalid); local b=f.spawn(); f.tick(b,20)
        assert(#f.calls==0 and #f.logs==1)
    end)
end
test("missing and disabled lists do not keep polling", function()
    for _, data in pairs({missing=false,empty=""}) do
        local f=fixture(data~=false and data or nil); local b=f.spawn(); f.tick(b,50)
        assert(#f.calls==0 and f.opens==1)
    end
end)
print("SESSION COMMAND TESTS PASSED: " .. passed)
