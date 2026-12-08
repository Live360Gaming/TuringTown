/**
 * An overlay scene (QuitConfirm, HostSettings) run on top of a TV screen. While it is open the screen below takes no
 * input (pointer or keyboard). If the screen below is stopped first (the director moved on to the next stage), the
 * overlay goes with it, so a dialog never outlives the screen it was opened from.
 */
export function openOverlay(scene, key, data = {}) {
    const overlays = scene.scene;
    setInputEnabled(scene, false);
    // Always with data: Phaser would hand an overlay started without any the data of its last visit.
    overlays.launch(key, data);
    overlays.bringToTop(key);
    const closeWithScreen = () => overlays.stop(key);
    scene.events.once('shutdown', closeWithScreen);
    overlays.get(key).events.once('shutdown', () => {
        scene.events.off('shutdown', closeWithScreen);
        if (scene.sys.isActive()) setInputEnabled(scene, true);
    });
}

/** Turns a scene's input on or off. The keyboard plugin has its own flag: disabling the input plugin alone does not stop key events. */
export function setInputEnabled(scene, on) {
    scene.input.enabled = on;
    scene.input.keyboard.enabled = on;
}
