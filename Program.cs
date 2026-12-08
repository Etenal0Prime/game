using System.Diagnostics;
using IslandsGame.Audio;
using IslandsGame.Core;
using IslandsGame.Render;

using IRenderer renderer = new VulkanRenderer();
renderer.Init("Islands", 1600, 900);

using var sound = new SoundSystem();
var world = new WorldState();
var clock = Stopwatch.StartNew();
double lastTime = clock.Elapsed.TotalSeconds;

while (!renderer.ShouldClose())
{
    double now = clock.Elapsed.TotalSeconds;
    float dt = MathF.Min((float)(now - lastTime), 0.05f);
    lastTime = now;

    InputState input = renderer.PollInput(world);
    world.Update(dt, input);
    sound.Update(world, dt);
    renderer.Render(world);
}
