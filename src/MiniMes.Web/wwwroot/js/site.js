// Keeps the clock in the header running. The server writes the first value.
const clock = document.getElementById('clock');
setInterval(() => {
    clock.textContent = new Date().toLocaleTimeString('en-GB');
}, 1000);
