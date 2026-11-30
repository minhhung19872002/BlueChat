using BlueChat.Media;

namespace BlueChat.Media.Tests;

public sealed class LayerAllocatorTests
{
    private static readonly long[] Camera = [150_000, 500_000, 1_200_000];

    private static TileDemand Tile(int asked = 2, bool speaker = false) => new(false, speaker, asked, Camera);

    [Fact]
    public void A_wide_link_gives_every_tile_what_it_asked_for()
    {
        var (layers, desired) = LayerAllocator.Allocate([Tile(), Tile(1), Tile(0)], 5_000_000);
        layers.Should().Equal(2, 1, 0);
        desired.Should().Be(1_200_000 + 500_000 + 150_000);
    }

    [Fact]
    public void A_narrow_link_keeps_every_tile_small_before_making_one_large_and_the_speaker_goes_first()
    {
        var (layers, _) = LayerAllocator.Allocate([Tile(), Tile(), Tile(speaker: true), Tile()], 1_400_000);
        // 4 × 150k = 600k for everyone; the 800k left lifts the speaker to the half layer (+350k) and then one more tile.
        layers.Should().Equal(1, 0, 1, 0);
    }

    [Fact]
    public void A_shared_screen_comes_before_everyone_and_tiles_that_do_not_fit_pause()
    {
        TileDemand screen = new(true, false, 0, [900_000]);
        var (layers, _) = LayerAllocator.Allocate([Tile(), Tile(speaker: true), screen], 1_200_000);
        layers.Should().Equal(new[] { -1, 0, 0 }, "screen 900k, then the speaker's 150k; the third tile no longer fits with 10 % spare");
    }

    [Fact]
    public void Layers_that_do_not_flow_are_skipped_and_unmeasured_sources_cost_nothing()
    {
        TileDemand paused = new(false, false, 2, [150_000, 0, 1_200_000]); // the sender paused the half layer
        LayerAllocator.Allocate([paused], 1_000_000).Layers.Should().Equal(new[] { 0 }, "full does not fit and half is not there");
        LayerAllocator.Allocate([paused], 2_000_000).Layers.Should().Equal(2);
        TileDemand fresh = new(false, false, 2, [0, 0, 0]);
        LayerAllocator.Allocate([fresh], 100_000).Layers.Should().Equal(new[] { 0 }, "nothing measured yet: the smallest layer");
    }

    [Fact]
    public void The_first_tile_keeps_its_smallest_layer_even_when_the_estimate_dips_below_it()
    {
        LayerAllocator.Allocate([Tile(speaker: true), Tile()], 50_000).Layers.Should().Equal(new[] { 0, -1 },
            "the main picture stays (small); the other pauses");
        LayerAllocator.Allocate([], 50_000).Layers.Should().BeEmpty();
    }
}
