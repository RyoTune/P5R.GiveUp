using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;

namespace P5R.GiveUp;

// ReSharper disable InconsistentNaming
public unsafe class GiveUpService
{
    private readonly DatSkillEfficacy* _killTargetEfficacy = (DatSkillEfficacy*)Marshal.AllocHGlobal(sizeof(DatSkillEfficacy));
    private DatUnit* _jokerUnit;
    
    private bool _ogCanEscape;
    private readonly bool* _giveUpRequested = (bool*)Marshal.AllocHGlobal(sizeof(bool));
    private readonly nint _giveUpLabel = Marshal.StringToHGlobalAnsi("Give up?");
    private IAsmHook? _guardLabelSwitchHook;
    private IAsmHook? _guardCanceledHook;
    
    private delegate void datSkillClearEfficacy(DatSkillEfficacy* efficacy);
    private readonly SHFunction<datSkillClearEfficacy> _datSkillClearEfficacy;
    
    private delegate nint datSkillAffect(DatUnit* unit, DatSkillEfficacy* efficacy, uint index);
    private readonly SHFunction<datSkillAffect> _datSkillAffect;
    
    private delegate void BTL_PushAuthenticCommandState(nint param_1, int param_2);
    private readonly SHFunction<BTL_PushAuthenticCommandState> _BTL_PushAuthenticCommandState;
    
    public GiveUpService()
    {
        *_giveUpRequested = false;
        
        _BTL_CanSelectPartyEscape = new(BTL_CanSelectPartyEscapeImpl, "48 89 5C 24 ?? 48 89 74 24 ?? 48 89 7C 24 ?? 55 41 54 41 55 41 56 41 57 48 8B EC 48 83 EC 60 33 F6");
        _btl_AuthenticCommand_ExecuteCommand = new(btl_AuthenticCommand_ExecuteCommandImpl, "48 89 5C 24 ?? 48 89 74 24 ?? 48 89 7C 24 ?? 55 41 54 41 55 41 56 41 57 48 8B EC 48 81 EC 80 00 00 00 4C 8B 89");
        _datSkillClearEfficacy = new("40 53 48 83 EC 20 BA BC 02 00 00");
        _datSkillAffect = new("40 56 57 48 83 EC 58 0F B7 82");
        _BTL_PushAuthenticCommandState = new("48 63 81 ?? ?? ?? ?? 4C 8B C9");
        
        Project.Scans.AddScan("JokerDatUnit",
            "48 8D 15 ?? ?? ?? ?? E8 ?? ?? ?? ?? 85 C0 0F 94 C0",
            result => _jokerUnit = (DatUnit*)Utilities.GetGlobalAddress((int*)(result + 3)));

        Project.Scans.AddScanHook("GuardLabelSwitch",
            "FF E1 48 8D 15 ?? ?? ?? ?? EB ?? 48 8D 15 ?? ?? ?? ?? EB ?? 48 8D 15 ?? ?? ?? ?? EB ?? 48 8D 15 ?? ?? ?? ?? EB ?? 48 8D 15 ?? ?? ?? ?? EB ?? 48 8D 15 ?? ?? ?? ?? EB ?? 48 8D 15 ?? ?? ?? ?? EB ?? 48 8D 15 ?? ?? ?? ?? EB ?? 48 8D 15 ?? ?? ?? ?? EB ?? 48 8D 15 ?? ?? ?? ?? EB ?? 48 8D 15 ?? ?? ?? ?? 48 8D 4D ?? E8 ?? ?? ?? ?? 41 B8 00 01 00 00 48 8D 95 ?? ?? ?? ?? 48 8D 4D ?? E8 ?? ?? ?? ?? F3 0F 10 0D ?? ?? ?? ?? 48 8D 05",
            (result, hooks) =>
            {
                result += 99;

                // Patch guard prompt text when used for give up.
                var patch = new[]
                {
                    "use64",
                    $"mov rax, {(nint)_giveUpRequested}",
                    "cmp byte [rax], 1",
                    "jne skip",
                    $"mov rdx, {_giveUpLabel}",
                    "skip:"
                };

                _guardLabelSwitchHook = hooks.CreateAsmHook(patch, result, AsmHookBehaviour.ExecuteFirst).Activate();
            });
        
        Project.Scans.AddScanHook("GuardCanceledBranch",
            "8B 57 ?? 45 33 C9 8B 4F ?? C6 44 24 ?? 01 C7 47 ?? 02 00 00 00 45 8D 41 ?? 48 C7 44 24 ?? FF FF FF FF E8 ?? ?? ?? ?? 89 47 ?? 48 63 8B ?? ?? ?? ?? 0F 10 83 ?? ?? ?? ?? 0F 11 83 ?? ?? ?? ?? 8D 41 ?? 89 83 ?? ?? ?? ?? 48 8D 41 ?? 48 C1 E0 06 0F 10 84 ?? ?? ?? ?? ?? 0F 11 83 ?? ?? ?? ?? 0F 10 84 ?? ?? ?? ?? ?? 0F 11 83 ?? ?? ?? ?? 0F 10 84 ?? ?? ?? ?? ?? 0F 11 83 ?? ?? ?? ?? 0F 10 84 ?? ?? ?? ?? ?? C6 83 ?? ?? ?? ?? 00 0F 11 83 ?? ?? ?? ?? 8B 84 ?? ?? ?? ?? ?? 89 83 ?? ?? ?? ?? EB",
            (result, hooks) =>
            {
                // Clear give up request when the guard prompt is canceled.
                var patch = new[]
                {
                    "use64",
                    $"mov rax, {(nint)_giveUpRequested}",
                    "mov byte [rax], 0",
                };

                _guardCanceledHook = hooks.CreateAsmHook(patch, result, AsmHookBehaviour.ExecuteFirst).Activate();
            });
    }
    
    private delegate byte BTL_CanSelectPartyEscape(nint param_1, nint param_2);
    private readonly SHFunction<BTL_CanSelectPartyEscape> _BTL_CanSelectPartyEscape;
    private byte BTL_CanSelectPartyEscapeImpl(nint param_1, nint param_2)
    {
        _ogCanEscape = _BTL_CanSelectPartyEscape.Hook!.OriginalFunction(param_1, param_2) == 1;
        return 1;
    }

    private delegate void btl_AuthenticCommand_ExecuteCommand(nint param_1, int param_2, int param_3);
    private readonly SHFunction<btl_AuthenticCommand_ExecuteCommand> _btl_AuthenticCommand_ExecuteCommand;

    private void btl_AuthenticCommand_ExecuteCommandImpl(nint param_1, int command, int param_3)
    {
        // Command 3: Escape
        // Command 4: Guard
        
        // Execute normal command logic for non-escapes
        // or escapes in battles that are normally allowed.
        if (command != 3 || _ogCanEscape)
        {
            _btl_AuthenticCommand_ExecuteCommand.Hook!.OriginalFunction(param_1, command, param_3);
            
            // Since we're reusing the guard prompt,
            // a give up command = Guard Command + Give Up Request.
            if (command == 4 && *_giveUpRequested)
            {
                *_giveUpRequested = false;
                _datSkillClearEfficacy.Wrapper(_killTargetEfficacy);
                _killTargetEfficacy->Count = 1;
                _killTargetEfficacy->First.HpDelta = -10000;
                _datSkillAffect.Wrapper(_jokerUnit, _killTargetEfficacy, DatSkillEfficacy.AllEntries);
            }
            
            return;
        }
        
        // Request give up using guard prompt.
        *_giveUpRequested = true;
        _BTL_PushAuthenticCommandState.Wrapper(param_1, 0x0B);
    }
}

[StructLayout(LayoutKind.Explicit, Size = 0x18)]
public struct DatUnit;

[StructLayout(LayoutKind.Explicit, Size = 0x1C)]
public struct DatSkillEfficacyEntry
{
    [FieldOffset(0x00)] public int HpDelta;
}

[StructLayout(LayoutKind.Explicit, Size = 0x2BC)]
public unsafe struct DatSkillEfficacy
{
    private const int Capacity = 24;
    private const int EntrySize = 0x1C;
    public const uint AllEntries = uint.MaxValue;

    [FieldOffset(0x000)] public fixed byte EntryStorage[Capacity * EntrySize];
    [FieldOffset(0x000)] public DatSkillEfficacyEntry First;
    [FieldOffset(0x2A8)] public ushort Count;
}