namespace Nightwave;

// Keep the production slot free. A radio render started during the final
// live piece can finish even after the standby goes on air.
internal sealed partial class Mixer
{
    Song? standby;
    Guid returnParent;
    int holdPosition=-1;

    internal bool ArmStandby(Song section,Song saved)
    {
        lock(gate)
        {
            if(setMode || now!=section || section.Deck==null || next!=null ||
                saved.Deck!=null || !keepSets || standby!=null) return false;
            standby=saved;
            return true;
        }
    }
    internal void DropStandby() { lock(gate) standby=null; }
    internal bool AcceptsAfter(Song? parent)
    {
        lock(gate) return (second??next??now)==parent ||
            (next==null && !setMode && returnParent!=Guid.Empty && parent?.Download.Id==returnParent);
    }

    // Run only after the true endpoint. Keep the recorded frame clock pinned.
    // The seam and the matched phrase are already prepared on the producer.
    void HoldSample(LiveDeck deck,out float l,out float r)
    {
        var song=deck.Song;
        var repeat=song.Repeat;
        int end=repeat?.From??deck.MusicalEnd;
        int start=repeat?.Entry??Math.Max(0,end-deck.Phrase(1));
        int span=end-start;
        if(holdPosition<0) holdPosition=(deck.MusicalEnd-start)%span;
        int pos=holdPosition;
        if(++holdPosition==span) holdPosition=0;
        int i=2*(start+pos);
        if(repeat!=null && pos<repeat.Audio.Length/2)
        {
            l=repeat.Audio[2*pos]; r=repeat.Audio[2*pos+1];
            return;
        }
        l=song.Pcm[i]; r=song.Pcm[i+1];
        if(repeat==null)
        {
            // Only tiny decoder prefixes lack enough samples for a matched seam.
            float edge=Math.Min(1f,Math.Min(pos,span-pos-1)/(Hz*.005f));
            l*=edge; r*=edge;
        }
    }
}
