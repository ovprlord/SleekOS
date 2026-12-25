/*
  DOWNLOAD ADDRESSES. Fill these in once the files are public, then publish the site again.
  While one is empty, the page says that download is coming soon. Once it has an address, a button appears.

    DOWNLOAD      where SleekHub.exe can be downloaded
    MOD_DOWNLOAD  where the Sleek Host .jar can be downloaded

  Use a full https:// address, for example the file's link on a public release page.
  Or put the file next to index.html and write its name, for example "SleekHub.exe".
*/
const DOWNLOAD = "https://github.com/ovprlord/SleekHub/releases/latest/download/SleekHub.zip";
const MOD_DOWNLOAD = "https://github.com/ovprlord/SleekHub/releases/latest/download/sleek-host.jar";

for (const [name, address] of Object.entries({ app: DOWNLOAD, mod: MOD_DOWNLOAD })) {
  if (!address.trim()) continue;
  for (const place of document.querySelectorAll(`[data-download="${name}"]`)) {
    const button = document.createElement("a");
    button.className = "button";
    button.href = address.trim();
    button.textContent = place.dataset.label;
    place.querySelector("[data-soon]").replaceWith(button);
    const note = place.querySelector("[data-note]");
    if (note) note.textContent = note.dataset.noteReady;
  }
}
