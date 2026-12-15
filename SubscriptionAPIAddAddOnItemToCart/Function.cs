using Amazon.Lambda.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScanPay.DataModel.Model;
using ScanPay.Subscription.Model;
using ScanPay.Utility.Model;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using static ScanPay.Utility.Model.ResponseStatusException;

// Assembly attribute to enable the Lambda function's JSON input to be converted into a .NET class.
[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.Json.JsonSerializer))]

namespace ScanPay.Lambda.AddOnItemToCart
{
    public class AddOnItemToCartRequest: LambdaRequest
    {
        // which account
        [JsonProperty("account_id")]
        public string AccountID { get; set; } = DefaultValue.EMPTY_STRING;

        [JsonProperty("owner_account_id")]
        public string OwnerAccountID { get; set; } = DefaultValue.EMPTY_STRING;

        [JsonProperty("quantity")]
        public long quantity { get; set; } = 0;

        [JsonProperty("addon_menu_item_id")]
        public string AddOnMenuItemID { get; set; } = DefaultValue.EMPTY_STRING;
    }

    public class Function : BaseLambdaClient
    {
        private const string OperationName = "AddOnItemToCart::FunctionHandler";

        public async Task<object> FunctionHandler(JObject request, ILambdaContext context)
        {
            return await ProxyExecApiAsync<AddOnItemToCartRequest, object>(
                context: context,
                operation: OperationName,
                request: request,
                action: async normalizedRequest =>
                {
                    Logger.Info($"AddOnItemToCart - request={JsonConvert.SerializeObject(normalizedRequest)}", context);
                    if (normalizedRequest.quantity <= 0)
                    {
                        throw ResponseStatusFactory.BadRequest("Please specify a valid quantity!");
                    }

                    string accountID = FormatValue.NotEmptyValue(normalizedRequest.OwnerAccountID) ? normalizedRequest.OwnerAccountID : normalizedRequest.AccountID;
                    await SubscriptionOperation.AddSubscriptionAddOnItemToCartAsync(accountID, normalizedRequest.AddOnMenuItemID, normalizedRequest.quantity, context);
                    return LambdaResponseFactory.Success<LambdaResponse>();
                },
                correlationID: GetCorrelationID(request, context),
                serviceName: "SubscriptionAPI",
                dataFactory: () => new Dictionary<string, string>
                {
                    ["component"] = "AddOnItemToCart",
                    ["lambda_request_id"] = context?.AwsRequestId ?? "",
                    ["operation"] = OperationName,
                });
        }
    }
}
