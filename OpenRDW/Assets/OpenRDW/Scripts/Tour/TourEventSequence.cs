internal sealed class TourEventSequence
{
    private int eventId;

    public int Next()
    {
        return ++eventId;
    }

    public void Reset()
    {
        eventId = 0;
    }
}
