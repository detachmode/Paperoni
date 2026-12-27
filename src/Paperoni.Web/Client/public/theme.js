try {
    const saved = localStorage.getItem('paperoni-theme');
    if (saved === 'light' || saved === 'dark') {
        document.documentElement.dataset.theme = saved;
    }
} catch {
    // Ignore storage restrictions in private browsing.
}
