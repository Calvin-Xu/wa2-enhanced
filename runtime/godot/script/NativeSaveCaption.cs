// SPDX-License-Identifier: MIT
// Only directly measured original slot captions; no inferred story ranges.
public static class NativeSaveCaption
{
    public static int SpecialRow(string script) => script switch
    {
        "4000" => 18,
        "6001" => 16,
        "6101" => 17,
        _ => -1
    };
}
