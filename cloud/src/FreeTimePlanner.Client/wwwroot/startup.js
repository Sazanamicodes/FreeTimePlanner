// Keep Blazor's integrity checks on every request; retry failed downloads with a fresh URL.
function plannerBootResource(type, name, defaultUri, integrity) {
    if (type === "dotnetjs") {
        const uri = new URL(defaultUri, document.baseURI);
        const version = document.querySelector('meta[name="planner-build"]')?.content || "local";
        uri.searchParams.set("planner-build", version);
        return uri.href;
    }
    return (async () => {
        for (let attempt = 0; attempt < 3; attempt++) {
            const uri = new URL(defaultUri, document.baseURI);
            if (attempt > 0) uri.searchParams.set("planner-retry", String(attempt));
            try {
                const response = await fetch(uri.href, { cache: "no-cache", integrity });
                if (!response.ok) throw new Error(`Download failed for ${name}: HTTP ${response.status}`);
                return response;
            } catch (error) {
                if (attempt === 2) throw error;
                await new Promise(resolve => setTimeout(resolve, 400 * (attempt + 1)));
            }
        }
    })();
}

Blazor.start({ loadBootResource: plannerBootResource }).catch(error => {
    console.error("Planner startup failed.", error);
    const loading = document.querySelector(".loading-progress-text");
    if (loading) loading.textContent = "We couldn't load the planner. Check your connection and reload.";
    const banner = document.getElementById("blazor-error-ui");
    if (banner) banner.style.display = "block";
});
