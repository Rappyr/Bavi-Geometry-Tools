using System;

namespace BaviGeometry.SimpleTransfer
{
    /// <summary>Why a target piece needs a look. The viewer names the reasons.</summary>
    [Flags]
    public enum PieceDoubt
    {
        None = 0,
        /// <summary>Two source pieces were almost equally good.</summary>
        CloseChoice = 1,
        /// <summary>Some vertices had several equally near points and were decided by position.</summary>
        PositionTies = 2,
        /// <summary>Another target piece chose the same source piece.</summary>
        SharedSource = 4,
        /// <summary>Some vertices had no UV partner in the chosen source piece.</summary>
        OutsideChoice = 8
    }
}
