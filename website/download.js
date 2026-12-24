const copyCommand = document.getElementById('copy-command');
const wingetCommand = document.getElementById('winget-command');
const copyStatus = document.getElementById('copy-status');

copyCommand.hidden = false;
copyCommand.addEventListener('click', async () => {
  try {
    if (!navigator.clipboard || !navigator.clipboard.writeText) {
      throw new Error('Clipboard access is unavailable');
    }
    await navigator.clipboard.writeText(wingetCommand.textContent);
    copyStatus.textContent = 'Command copied to clipboard.';
  } catch (error) {
    console.warn('Could not copy the command:', error);
    copyStatus.textContent = 'Could not copy the command. Please select and copy it manually.';
  }
});
