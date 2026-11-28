using RecompOne.Runtime.Context;
using RecompOne.Runtime.Memory;

namespace JetMoto2;

// Memory card saves "vanished": the game names each save
// "BASCUS-94167 <2 letters><rand()>", which is the full 20 characters whenever
// rand() has five digits. Before saving, loading or showing a block, it checks
// the save exists by listing the card with firstfile/nextfile and strcmp-ing
// each entry's name. RecompOne's BIOS writes a 20-character name with no
// terminator and puts the 0x50 attribute byte right after it, so strcmp saw
// "...12345P" and never matched: the file was on the card but Load Game said
// it wasn't, and the save screen showed the block as Empty yet asked to
// overwrite it. On the real console these checks match, so the name the game
// reads back is terminated. Terminate it after each firstfile/nextfile call.
public static class CardPatches
{
    private const int NameLen = 20;

    public static void AfterDirEntry(CpuContext c, IMemory m)
    {
        var dir = c.V0;
        if (dir == 0u) return;
        for (uint i = 0; i < NameLen; i++)
            if (m.ReadU8(dir + i) == 0)
                return;
        m.WriteU8(dir + NameLen, 0);
    }
}
