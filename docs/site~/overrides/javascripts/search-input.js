{
    // Material 9.8 reads the field on keyup and ignores unchanged values. A direct edit can have
    // no key release. Notify only the field so the page's keyboard shortcuts stay untouched.
    const query = document.querySelector('[data-md-component="search-query"]');
    const refresh = (event) => {
        if (!event.isComposing) query.dispatchEvent(new Event("keyup"));
    };
    query?.addEventListener("input", refresh);
    query?.addEventListener("compositionend", refresh);
}
