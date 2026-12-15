using Amazon.Lambda.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScanPay.DataModel.Model;
using ScanPay.Subscription.Model;
using ScanPay.SubscriptionService;
using ScanPay.Utility.Model;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// Assembly attribute to enable the Lambda function's JSON input to be converted into a .NET class.
[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.Json.JsonSerializer))]

namespace ScanPay.Lambda.GetSubscriptionAddOnItems
{
    public class Function : BaseLambdaClient
    {
        private const string OperationName = "GetSubscriptionAddOnItems::FunctionHandler";

        public async Task<object> FunctionHandler(JObject request, ILambdaContext context)
        {
            return await ProxyExecApiAsync<GetSubscriptionAddOnItemsRequest, object>(
                context: context,
                operation: OperationName,
                request: request,
                action: async normalizedRequest =>
                {
                    List<SubscriptionAddOnItem> items = null;
                    if (FormatValue.EmptyValue(normalizedRequest.StatusState))
                    {
                        items = await SubscriptionOperation.GetSubscriptionAddOnItemsAsync(normalizedRequest.AccountID, context);
                    }
                    else
                    {
                        items = await SubscriptionOperation.GetSubscriptionAddOnItemsByStatusAsync(normalizedRequest.AccountID, normalizedRequest.StatusState, context);
                    }
                    return items;
                },
                correlationID: GetCorrelationID(request, context),
                serviceName: "SubscriptionAPI",
                dataFactory: () => new Dictionary<string, string>
                {
                    ["component"] = "GetSubscriptionAddOnItems",
                    ["lambda_request_id"] = context?.AwsRequestId ?? "",
                    ["operation"] = OperationName,
                });
        }
    }
}
