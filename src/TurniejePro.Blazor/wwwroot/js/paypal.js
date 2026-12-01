// Przycisk PayPal (JS SDK) dla opłaty wpisowej drużyny. Wywoływane z komponentu EntryFeePayment.
// Zamówienie tworzy i zatwierdza serwer (przez C#), a PayPal tylko pokazuje okienko płatności.
window.tpPayPal = {
    loadSdk: function (clientId, currency) {
        if (window.paypal) {
            return Promise.resolve();
        }

        return new Promise(function (resolve, reject) {
            var script = document.createElement('script');
            script.src = 'https://www.paypal.com/sdk/js?client-id=' + encodeURIComponent(clientId)
                + '&currency=' + encodeURIComponent(currency);
            script.onload = resolve;
            script.onerror = function () { reject(new Error('Nie udało się wczytać PayPal SDK.')); };
            document.head.appendChild(script);
        });
    },

    render: function (containerId, dotNetRef) {
        window.paypal.Buttons({
            createOrder: function () {
                return dotNetRef.invokeMethodAsync('CreateOrderAsync');
            },
            onApprove: function (data) {
                return dotNetRef.invokeMethodAsync('CaptureAsync', data.orderID);
            },
            onCancel: function () {
                return dotNetRef.invokeMethodAsync('CancelAsync');
            },
            onError: function () {
                return dotNetRef.invokeMethodAsync('ReportErrorAsync');
            }
        }).render('#' + containerId);
    }
};
